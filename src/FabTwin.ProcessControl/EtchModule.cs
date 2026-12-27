using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.ProcessControl;

// One explicitly qualified chamber/product/operation/revision per laboratory session.
public record EtchState(EtchSeed Seed,int Count,string? Latest,string Disturbance,decimal Drift,
    decimal? PriorMean,ImmutableArray<decimal> History,Adjustment? Pending,CommandEnvelope? Blocked=null)
{
    public const string Key="etch/control";
    public static EtchState? From(JsonElement? value)=>value is {} v?CanonicalJson.Deserialize<EtchState>(v):null;
}
public record EtchChange(EtchState State,EtchRun? Run);
public record EtchTick(string Key,long Version);
public record EtchInjection(string Kind);
public sealed class EtchModule : ICommandHandler
{
    public const string Configure="etch.configure",Inject="etch.inject",Sample="etch.sample",
        Measure="etch.measure",Evaluate="etch.evaluate";
    public static JsonElement Encode<T>(T x)=>CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(x));
    public static void Emit(ITransitionDraft draft,string type,EtchState state,EtchRun? run=null)=>
        draft.Publish(new(type,1,run?.RunId??EtchState.Key,"etch",Encode(new EtchChange(state,run))));
    public static SimulationState Apply(Fact fact,SimulationState state)
    {
        var change=CanonicalJson.Deserialize<EtchChange>(fact.Payload);
        var s=change.State;
        var previous=EtchState.From(state.Get(EtchState.Key));
        if((previous==null)!=(fact.Type=="EtchConfigured") || previous!=null && previous.Seed!=s.Seed)
            throw new InvalidDataException("Changed process context");
        if(change.Run is {} run)
        {
            if(run.Snapshot.Digest!=s.Seed.Release.Digest || run.Key!=s.Latest || run.Number!=s.Count)
                throw new InvalidDataException("Etch binding mismatch");
            state=state.Set(run.Key,Encode(run));
        }
        return state.Set(EtchState.Key,Encode(s));
    }

    public static void Schedule(ITransitionDraft draft,EtchRun run,string type,SimTime now,long delay)
    {
        var token=new EtchTick(run.Key,run.WorkVersion);
        draft.ScheduleAfter(new($"{type}/{run.RunId}/{run.WorkVersion}/{run.Samples.Length}",type,1,
            EtchState.Key,"process-control",now,EventPhase.Domain,Encode(token)),new(delay));
    }

    public void Plan(CommandEnvelope command,IReadView view,ITransitionDraft draft)
    {
        var state=EtchState.From(view.Get(EtchState.Key));
        if(command.Type==Configure && command.CommandId=="seed/etch" && state==null)
        {
            var seed=CanonicalJson.Deserialize<EtchSeed>(command.Payload);
            if(!seed.Profile.Valid || seed.Release.Digest!=CanonicalJson.Hash(seed.Release.Body))
                throw new InvalidDataException("Invalid synthetic profile");
            Emit(draft,"EtchConfigured",new(seed,0,null,"None",0,null,[],null));
            return;
        }
        if(state==null){draft.Reject("Process control disabled");return;}
        if(command.Type==Inject)
        {
            var kind=CanonicalJson.Deserialize<EtchInjection>(command.Payload).Kind;
            if(kind is not ("None" or "Pressure" or "Spike" or "Dropout" or "Drift"))
                draft.Reject("Unknown disturbance");
            else Emit(draft,"EtchDisturbanceSelected",state with {Disturbance=kind});
            return;
        }
        var tick=CanonicalJson.Deserialize<EtchTick>(command.Payload);
        if(command.CausationId==null || state.Latest!=tick.Key || view.Get(tick.Key) is not {} value)return;
        var run=CanonicalJson.Deserialize<EtchRun>(value);
        if(tick.Version!=run.WorkVersion)return;
        var p=state.Seed.Profile;
        if(command.Type==Sample && run.Status=="Processing")
        {
            var sampled=EtchModel.Sample(run,state.Seed.Seed,view.Now.Microseconds);
            Emit(draft,"SensorBatchCaptured",state,sampled);
            return;
        }
        if(command.Type==Measure && run.Status=="Completed" && run.Result==null)
        {
            var measured=EtchModel.Measure(state.Seed,run);
            var pending=new Adjustment(run.Number,0,0,run.Input,run.Input,run.Input,"Pending",false);
            run=run with {Status="Measured",Result=new(view.Now.Microseconds,measured,null,pending)};
            Emit(draft,"ProcessMeasurementAvailable",state,run);
            Schedule(draft,run,Evaluate,view.Now,0);
            return;
        }
        if(command.Type!=Evaluate || run.Status!="Measured" || run.Result is not {} result ||
            state.Pending?.Source>=run.Number)return;
        var severe=run.Detections.Any(d=>d.Code!="ProcessDrift");
        var decision=Quality.Decide(p,run.Number,run.Input,state.Pending?.Estimate??0,result.Measured,severe);
        var spc=result.Measured is {} x?Quality.Evaluate(p,state.History,x):null;
        var updated=state with { Pending=decision,
            History=result.Measured is {} y?[..state.History.Append(y).TakeLast(7)]:[] };
        Emit(draft,"ProcessQualityEvaluated",updated,run with { Status="Evaluated",
            Result=result with {Spc=spc,Decision=decision} });
    }
}
