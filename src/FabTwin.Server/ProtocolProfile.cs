using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.ProcessControl;
using System.Globalization;
using Secs4Net;
using static Secs4Net.Item;

namespace FabTwin.Server;

internal sealed partial class ProtocolEndpoint
{
    const string Tool="etch-a";
    static readonly EquipmentId Target=new(Tool);
    static readonly string[] Labels=["EquipmentID","CommunicationState","ControlState","ProcessingState",
        "RecipeID","RecipeRevision","LotID","CarrierID","WaferID","ChamberID","ProcessedWaferCount","AlarmCount",
        "SimulationTime","LoadLockPressure","ProcessJobID","ControlJobID"];
    static T? Read<T>(SimulationState state,string key) where T:class =>
        state.Get(key) is { } body?CanonicalJson.Deserialize<T>(body):null;
    SimulationState State=>owner.ProtocolClock.State;
    EquipmentState ToolState=>Read<EquipmentState>(State,EquipmentState.Key(Target))!;
    static EquipmentJobs Jobs(SimulationState state)=>Read<EquipmentJobs>(state,EquipmentJobs.Key(Target))??EquipmentJobs.Empty;
    static int Alarms(EquipmentState tool)=>tool.Faults.Length+tool.Chambers.Sum(c=>c.Faults.Length);
    Dictionary<int,string> Variables()
    {
        var tool=ToolState;
        var chamber=tool.Chambers.Single();
        var jobs=Jobs(State);
        var pj=jobs.ProcessJobs.LastOrDefault(p=>p.ControlId!=null && p.ControlId==jobs.Active?.ControlId);
        var visit=Read<MesState>(State,MesModule.StateKey)?.Visits.FirstOrDefault(v=>pj!=null && v.ProcessJobId==pj.Id);
        var material=Read<MaterialState>(State,MaterialModule.StateKey);
        var carrier=material?.Carriers.FirstOrDefault(c=>c.Location.Kind==CarrierLocationKind.LoadPort &&
            tool.LoadPorts.Any(p=>p.Definition.Id.Value==c.Location.Owner));
        var wafer=material?.Wafers.FirstOrDefault(w=>w.Location.Owner==Tool && w.Location.Position==chamber.Definition.Id.Value);
        var result=new Dictionary<int,string>(){
            [1001]=Tool,[1002]=communicating?"Communicating":"NotCommunicating",
            [1003]=online?"Online"+tool.Control:"Offline",
            [1004]=Alarms(tool)>0?"Fault":chamber.Processing.ToString(),[1005]=pj?.RecipeId??"",
            [1006]=pj?.Snapshot?.Body.Revision.ToString()??"",[1007]=visit?.LotId??"",
            [1008]=carrier?.Id.Value??"",[1009]=wafer?.Id.Value??"",[1010]=chamber.Definition.Id.Value,
            [1011]=jobs.ProcessJobs.Sum(p=>p.Processed.Length).ToString(),[1012]=Alarms(tool).ToString(),
            [1013]=owner.ProtocolClock.Now.Microseconds.ToString(),[1015]=pj?.Id??"",[1016]=jobs.Active?.ControlId??""};
        AppendProcess(result);
        return result;
    }

    static readonly string[] ProcessLabels=["ChamberTemperature","ProcessPressure","RFPower","GasFlow",
        "LastMeasuredEtchDepth","LastFdcStatus","LastSpcStatus","R2RControlMode","LastAppliedAdjustment","EffectiveRFPower",
        "ActiveWafer","SampleTimeUs","PressureValid","MeasuredWafer","MeasurementTimeUs","MeasurementValid"];
    void AppendProcess(Dictionary<int,string> values)
    {
        var state=Read<EtchState>(State,EtchState.Key);
        if(state==null)return;
        var latest=state.Latest==null?null:Read<EtchRun>(State,state.Latest);
        var last=latest?.Result!=null?latest:State.Values.Where(e=>e.Key.StartsWith("etch/run/",StringComparison.Ordinal))
            .Select(e=>CanonicalJson.Deserialize<EtchRun>(e.Value)).Where(r=>r.Result!=null).MaxBy(r=>r.Number);
        var sample=latest?.Samples.LastOrDefault();
        string Number(decimal? x)=>x?.ToString(CultureInfo.InvariantCulture)??"";
        string[] items=[Number(sample?.Temperature),Number(sample?.Pressure),Number(sample?.Rf),Number(sample?.Flow),
            Number(last?.Result?.Measured),last==null?"":string.Join(",",last.Detections.Select(d=>d.Code)),
            last?.Result?.Spc is {} spc?string.Join(",",spc.Rules):"",state.Seed.Profile.Mode,
            Number(latest?.Input-state.Seed.Profile.Nominal),Number(latest?.Input),
            latest?.Wafer??"",Number(sample?.Time),sample==null?"":sample.Pressure==null?"0":"1",
            last?.Wafer??"",Number(last?.Result?.Time),last==null?"":last.Result!.Measured==null?"0":"1"];
        for(int i=0;i<items.Length;i++)values.Add(1101+i,items[i]);
    }

    static string ProgramId(RecipeRelease release)=>release.Body.Id+"@"+release.Body.Revision;
    IEnumerable<RecipeRelease> Programs()
    {
        var rms=Read<RecipeState>(State,RecipeState.Key)!;
        return rms.Catalog.Releases.Where(r=>r.Body.Equipment==Tool && rms.Available(r));
    }
    static Item Code(int code)=>B((byte)code);
    static Item Ack(int code)=>L(Code(code),L());
    static Item Model()=>L(A("FABTWIN"),A("5A"));
    Item? Respond(HsmsFrame f,Item? data)
    {
        switch(f.S,f.Function)
        {
            case (1,1) when data==null:return Model();
            case (1,13) when data is { Format:SecsFormat.List,Count:0 }:
                communicating=true;return L(Code(0),Model());
            case (1,17) when data==null:
                if(!communicating)return Code(1);
                if(online)return Code(2);
                online=true;Event(2001,"Online");return Code(0);
            case (1,15) when data==null && communicating:
                if(online){online=false;Event(2002,"Offline");}
                return Code(0);
            case (2,41):return RemoteCommand(f,data);
        }
        if(!communicating)throw new ArgumentException();
        switch(f.S,f.Function)
        {
            case (1,3) or (1,11) when data is {Format:SecsFormat.List,Count:<=64}:
                var values=Variables();
                var ids=data.Count==0?values.Keys.ToArray():data.Items.Select(i=>i.Count==1?i.Format switch
                {
                    SecsFormat.U4=>(int)i.FirstValue<uint>(),SecsFormat.U2=>i.FirstValue<ushort>(),
                    _=>throw new ArgumentException()
                }:throw new ArgumentException()).ToArray();
                return L(ids.Select(id=>f.Function==3?
                    values.TryGetValue(id,out var v)?A(v):L():
                    L(U4((uint)id),A(values.ContainsKey(id)?(id>=1101?ProcessLabels[id-1101]:Labels[id-1001]):""),A(id is 1013 or 1112 or 1115?"us":""))));
            case (7,19) when data==null:return L(Programs().Select(r=>A(ProgramId(r))));
            case (7,5) when data is {Format:SecsFormat.ASCII}:
                var recipe=Programs().FirstOrDefault(r=>ProgramId(r)==data.GetString());
                return recipe==null?L():L(A(ProgramId(recipe)),B(CanonicalJson.Serialize(recipe).ToArray()));
            default:return null;
        }
    }
    Item RemoteCommand(HsmsFrame f,Item? data)
    {
        if(data is not { Format:SecsFormat.List,Count:2 } || data[0].Format!=SecsFormat.ASCII ||
            data[1].Format!=SecsFormat.List)return Ack(3);
        string command=data[0].GetString();
        if(command is not ("PAUSE" or "RESUME"))return Ack(1);
        if(data[1].Count!=0)
        {
            var cp=data[1][0];
            if(cp is not {Format:SecsFormat.List,Count:2} || cp[0].Format!=SecsFormat.ASCII)return Ack(3);
            string name=cp[0].GetString();
            int err=name!="EQID"?1:cp[1].Format!=SecsFormat.ASCII?3:cp[1].GetString()!=Tool||data[1].Count!=1?2:0;
            if(err!=0)return L(Code(3),L(L(A(name),Code(err))));
        }
        if(!communicating || !online || ToolState.Control!=EquipmentControl.Remote || Alarms(ToolState)!=0)return Ack(2);
        try
        {
            string id=$"hsms/{generation}/{f.SystemBytes}/{owner.ProtocolClock.CommitSequence}";
            owner.Remote(command=="PAUSE"?"process-pause":"process-resume",id);
            Record("SYS","Committed",null,command+" "+id);
            return Ack(0);
        }
        catch(InvalidOperationException e){Record("SYS","Rejected",null,e.Message);return Ack(2);}
    }

    void Event(uint ceid,string reason)
    {
        if(!communicating)return;
        var v=Variables();
        var commit=owner.ProtocolClock.CommitSequence;
        Report(6,11,L(U4((uint)commit),U4(ceid),L(L(U4(1),L(A(Tool),A(reason),A(v[1013]),A(v[1007]),
            A(v[1008]),A(v[1009]),A(v[1005]),A(v[1006]),A(v[1015]),A(v[1016]))))));
    }
    public void Observe(CommitRecord record,SimulationState previous)
    {
        if(!communicating || record.Facts.IsEmpty)return;
        var before=Jobs(previous);
        var after=Jobs(State);
        string? AtPort(SimulationState state)=>Read<MaterialState>(state,MaterialModule.StateKey)?.Carriers
            .FirstOrDefault(c=>c.Location.Kind==CarrierLocationKind.LoadPort &&
                ToolState.LoadPorts.Any(p=>p.Definition.Id.Value==c.Location.Owner))?.Id.Value;
        if (record.Facts.Any(f=>f.Type=="material.carrier-custody-transferred") && AtPort(previous)!=AtPort(State))
        {
            if(AtPort(previous) is { } left) Event(2102,"CarrierRemoved/"+left);
            if(AtPort(State) is { } arrived) Event(2101,"CarrierArrived/"+arrived);
        }
        foreach(var fact in record.Facts)
        {
            if(fact.Type is "ProcessMeasurementAvailable" or "ProcessQualityEvaluated" or "EtchCompleted" or "EffectiveInputBound")
            {
                var run=CanonicalJson.Deserialize<EtchChange>(fact.Payload).Run!;
                if(fact.Type=="ProcessMeasurementAvailable")Event(2701,"EtchDepth/"+run.Wafer+"/"+Variables()[1105]);
                if(fact.Type=="EtchCompleted")
                    foreach(var d in run.Detections)Event(2702,d.Code+"/"+run.Wafer);
                if(fact.Type=="ProcessQualityEvaluated" && run.Result?.Spc is {} point && (point.Ooc||point.Oos))
                    Event(2703,"SPC/"+run.Wafer);
                if(fact.Type=="ProcessQualityEvaluated" && run.Result!.Decision.Reason is "MonitorOnly" or "Auto" or "Saturated" or "Step")
                    Event(2704,"R2R/"+run.Wafer);
                if(fact.Type=="EffectiveInputBound" && run.Input!=Read<EtchState>(State,EtchState.Key)!.Seed.Profile.Nominal)
                    Event(2705,(run.Source!=null?"Applied/":"Retained/")+run.Wafer);
            }
            uint ceid=fact.Type switch {
                EquipmentFacts.ProcessingStarted=>2301,EquipmentFacts.ProcessingCompleted=>2302,
                EquipmentFacts.WaferTransferCompleted=>2303,EquipmentFacts.ControlChanged=>2003,
                EquipmentFacts.WorkPaused=>2310,EquipmentFacts.WorkResumed=>2311,
                "RecipeWithdrawn"=>2601,
                "DeviceCarrierVerificationChanged" when fact.Payload.GetProperty("accessGranted").GetBoolean()=>2103,
                _=>0u
            };
            if(ceid!=0 && (fact.Subject==Tool || ceid==2601))
            {
                // SVID 1009 describes the chamber after commit, even for a return to the FOUP.
                var reason=fact.Type;
                if(ceid==2303 && CanonicalJson.Deserialize<RobotChanged>(fact.Payload).CompletedTransfer is { } transfer)
                    reason+="/"+transfer.Wafer.Value;
                Event(ceid,reason);
            }
        }
        if(after.ProcessJobs.Length>before.ProcessJobs.Length)
            foreach(var created in after.ProcessJobs.Where(p=>!before.ProcessJobs.Any(old=>old.Id==p.Id)))
                Event(2201,"ProcessJobCreated/"+created.Id);
        if(before.Active==null && after.Active!=null)
        {
            Event(2202,"ControlJobStarted");
            if(after.ProcessJobs.Any(p=>p.Snapshot!=null))Event(2203,"RecipeSnapshotBound");
        }
        if(after.ProcessJobs.Count(p=>p.Status==ProcessJobStatus.Completed)>before.ProcessJobs.Count(p=>p.Status==ProcessJobStatus.Completed))
            Event(2402,"ProcessJobCompleted/"+after.ProcessJobs.Last(p=>p.Status==ProcessJobStatus.Completed).Id);
        if(after.ControlJobs.Count(c=>c.Status==ControlJobStatus.Completed)>before.ControlJobs.Count(c=>c.Status==ControlJobStatus.Completed))
            Event(2403,"ControlJobCompleted/"+after.ControlJobs.Last(c=>c.Status==ControlJobStatus.Completed).Id);
        var old=Read<EquipmentState>(previous,EquipmentState.Key(Target))!;
        void Alarm(uint id,bool raised,string text)
        {
            if(!communicating)return;
            Report(5,1,L(Code(raised?133:5),U4(id),A(text)));
            Event(raised?2501u:2502u,text);
        }
        var current=ToolState;
        if(old.Faults.IsEmpty!=current.Faults.IsEmpty)Alarm(3001,!current.Faults.IsEmpty,"Equipment fault");
        if(old.Chambers.Single().Faults.IsEmpty!=current.Chambers.Single().Faults.IsEmpty)
            Alarm(3002,!current.Chambers.Single().Faults.IsEmpty,"Chamber fault");
    }
}
