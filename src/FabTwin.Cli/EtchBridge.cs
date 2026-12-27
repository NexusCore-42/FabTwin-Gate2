using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.ProcessControl;
using static FabTwin.ProcessControl.EtchModule;

namespace FabTwin.Cli;

// Participate in the existing atomic equipment transition. The bridge owns no process state.
internal sealed class EtchBridge(ICommandHandler inner) : ICommandHandler
{
    public void Plan(CommandEnvelope command,IReadView view,ITransitionDraft draft)
    {
        if(EtchState.From(view.Get(EtchState.Key)) is not {} state)
        {
            inner.Plan(command,view,draft);
            return;
        }
        var capture=new Capture(draft);
        inner.Plan(command,view,capture);
        foreach(var fact in capture.Changes)
        {
            if(fact.Type==MesModule.HoldReleasedFact)
            {
                if(state.Blocked is {} tick && Current(state,view)?.Lot==fact.Payload.GetProperty("definition").GetProperty("id").GetString())
                {
                    Emit(draft,"ProcessBlockReleased",state with {Blocked=null});
                    draft.ScheduleAt(tick with { CommandId="reopen/"+tick.CommandId },view.Now);
                }
                continue;
            }
            var change=CanonicalJson.Deserialize<ChamberChanged>(fact.Payload);
            var body=state.Seed.Release.Body;
            if(body.Equipment!=change.Equipment.Value || body.Chamber!=change.Chamber.Definition.Id.Value)continue;
            if(fact.Type==EquipmentFacts.ProcessingStarted)
            {
                var work=change.Chamber.Work!;
                var jobs=CanonicalJson.Deserialize<EquipmentJobs>(view.Get(EquipmentJobs.Key(change.Equipment))!.Value);
                var pj=jobs.ProcessJobs.Single(p=>p.ControlId==jobs.Active!.ControlId && p.Material.Any(m=>m.Wafer==work.Wafers.Single()));
                var snapshot=pj.Snapshot!;
                var mes=MesModule.Read(view)!;
                var visit=mes.Visits.Single(v=>v.Id==snapshot.VisitId);
                var lot=mes.Lots.Single(l=>l.Definition.Id==visit.LotId);
                if(snapshot.Body!=body || snapshot.Digest!=state.Seed.Release.Digest ||
                    body.Product!=lot.Definition.Product || body.Operation!=visit.OperationId ||
                    Current(state,view) is {Status:not "Evaluated"})
                    throw new InvalidDataException("Unqualified or overlapping etch operation");
                var p=state.Seed.Profile;
                var applied=state.Pending is { Reason:"Auto" or "Saturated" or "Step" } && p.Mode=="Auto";
                var input=state.Pending?.Next??p.Nominal;
                var count=state.Count+1;
                var drift=state.Drift+(count==1?0:p.Drift)+(state.Disturbance=="Drift"?0.7m:0);
                var run=new EtchRun(count,work.OperationId,visit.LotId,pj.Carrier.Value,work.Wafers.Single().Value,
                    snapshot,view.Now.Microseconds,view.Now.Microseconds,0,work.Version,"Processing",state.Disturbance,
                    drift,input,applied?state.Pending!.Source:null,[],[]);
                state=state with {Count=count,Latest=run.Key,Drift=drift,
                    Disturbance=state.Disturbance=="Drift"?"Drift":"None"};
                BeginSegment(state,run,view,draft);
                continue;
            }
            if(Current(state,view) is not {} active || active.Status is not ("Processing" or "Paused"))continue;
            if(fact.Type=="DeviceJobWorkAborted")
            {
                Emit(draft,"EtchInterrupted",state,active with {Status="Interrupted"});
                continue;
            }
            var w=change.Chamber.Work??change.CompletedWork;
            if(w?.OperationId!=active.RunId)continue;
            if(fact.Type==EquipmentFacts.WorkResumed)
            {
                BeginSegment(state,active with { Status="Processing",WorkVersion=w.Version,SegmentStart=view.Now.Microseconds },view,draft);
                continue;
            }
            var sampled=EtchModel.Sample(active,state.Seed.Seed,view.Now.Microseconds);
            if(fact.Type==EquipmentFacts.WorkPaused)
            {
                Emit(draft,"EtchPaused",state,sampled with {Status="Paused",WorkVersion=w.Version,
                    Elapsed=active.Snapshot.Body.DurationUs-w.Remaining.Microseconds});
                continue;
            }
            if(fact.Type!=EquipmentFacts.ProcessingCompleted)continue;
            if(sampled.Samples.Length!=12)throw new InvalidDataException("Incomplete trace");
            var alerts=Quality.Detect(state.Seed.Profile,sampled.Samples,state.PriorMean);
            var done=sampled with { Status="Completed",Completed=view.Now.Microseconds,
                Actual=EtchModel.Depth(state.Seed,sampled),Detections=alerts,Elapsed=active.Snapshot.Body.DurationUs };
            Emit(draft,"EtchCompleted",state with {PriorMean=Quality.Mean(done.Samples)},done);
            Schedule(draft,done,Measure,view.Now,state.Seed.Profile.Delay);
        }
    }

    static void BeginSegment(EtchState state,EtchRun run,IReadView view,ITransitionDraft draft)
    {
        var first=EtchModel.Sample(run,state.Seed.Seed,view.Now.Microseconds);
        Emit(draft,run.Samples.IsEmpty?"EffectiveInputBound":"EtchSegmentStarted",state,first);
        long left=run.Snapshot.Body.DurationUs-run.Elapsed;
        if(left>=2)Schedule(draft,first,Sample,view.Now,left/2);
    }
    static EtchRun? Current(EtchState state,IReadView view)=>state.Latest!=null &&
        view.Get(state.Latest) is {} v?CanonicalJson.Deserialize<EtchRun>(v):null;

    // The equipment has already verified completion and return to the original slot.
    public static bool Block(CommandEnvelope tick,IReadView view,ITransitionDraft draft)
    {
        if(EtchState.From(view.Get(EtchState.Key)) is not {} state || Current(state,view) is not {} run ||
            !run.Detections.Any(d=>d.Action=="BlockNextRun") || tick.CommandId.StartsWith("reopen/",StringComparison.Ordinal))
            return false;
        var lot=MesModule.Read(view)!.Lots.Single(l=>l.Definition.Id==run.Lot);
        Emit(draft,"ProcessBlocked",state with {Blocked=tick});
        if(lot.Status!=LotState.Held)
            draft.Schedule(new("hold/"+run.RunId,MesCommands.Hold,1,MesModule.StateKey,"fdc",view.Now,EventPhase.Domain,
                Encode(new LotAction(run.Lot,null,"FDC/"+run.RunId+"/"+run.Detections[0].Code))));
        return true;
    }

    sealed class Capture(ITransitionDraft draft):ITransitionDraft
    {
        public List<FactDraft> Changes {get;}=[];
        public void Publish(FactDraft fact)
        {
            draft.Publish(fact);
            if(fact.Type is EquipmentFacts.ProcessingStarted or EquipmentFacts.ProcessingCompleted or EquipmentFacts.WorkPaused
                or EquipmentFacts.WorkResumed or "DeviceJobWorkAborted" or MesModule.HoldReleasedFact)Changes.Add(fact);
        }
        public void Schedule(CommandEnvelope c)=>draft.Schedule(c);
        public void ScheduleAt(CommandEnvelope c,SimTime t)=>draft.ScheduleAt(c,t);
        public void ScheduleAfter(CommandEnvelope c,SimDuration t)=>draft.ScheduleAfter(c,t);
        public void Cancel(string id)=>draft.Cancel(id);
        public ulong NextRandom(string stream)=>draft.NextRandom(stream);
        public void Reject(string reason)=>draft.Reject(reason);
    }
}
