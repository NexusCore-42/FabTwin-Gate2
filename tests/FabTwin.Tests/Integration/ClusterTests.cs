using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using Xunit;
using K = FabTwin.Contracts.Gate2.WaferLocationKind;

namespace FabTwin.Tests.Integration;

public sealed class ClusterTests
{
    private static Gate3bScenarioConfiguration Config => Gate3bScenarioConfiguration.Load(
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3d2_cluster.yaml"));
    private static T Read<T>(IProductionSession session, string key) =>
        CanonicalJson.Deserialize<T>(session.QueryState().State.Get(key)!.Value);
    private static EquipmentState Tool(IProductionSession session) => Read<EquipmentState>(session, "equipment/etch-a");

    [Fact]
    public void PressureAndAccessAreFailClosed()
    {
        var atm = new LockEnvironment();
        Assert.True(atm.Allows(false,K.AlignerSlot,K.LoadLockSlot));
        Assert.False(atm.Allows(true,K.LoadLockSlot,K.ChamberSlot));
        Assert.False(atm.Allows(false,K.CarrierSlot,K.ChamberSlot));
        Assert.True(atm.MatchesStage(JobPhase.Align));
        Assert.False(atm.MatchesStage(JobPhase.Vent));
        Assert.False((atm with { Pressure = Pressure.Vacuum }).MatchesStage(JobPhase.PumpDown));
        Assert.False((atm with { Pressure = Pressure.Pumping }).MatchesStage(null));
        Assert.False((atm with { Pressure = (Pressure)99 }).MatchesStage(null));
        Assert.True((atm with { Pressure = Pressure.Venting }).MatchesStage(JobPhase.Vent));
        Assert.False(atm.CanCycleTo(Pressure.Vacuum));
        Assert.False((atm with { Door = OpenDoor.Atmospheric }).CanCycleTo(Pressure.Pumping));
        foreach (var p in new[] { Pressure.Pumping, Pressure.Venting, (Pressure)99 })
        {
            var busy = atm with { Pressure = p };
            Assert.False(busy.Allows(true,K.LoadLockSlot,K.ChamberSlot));
            Assert.False(busy.Allows(false,K.LoadLockSlot,K.BufferSlot));
        }
        var vacuum = atm with { Pressure = Pressure.Vacuum };
        Assert.False(vacuum.Allows(false,K.LoadLockSlot,K.ChamberSlot));
        Assert.False(vacuum.Allows(false,K.LoadLockSlot,K.BufferSlot));
        Assert.True(vacuum.Allows(true,K.LoadLockSlot,K.ChamberSlot));
        Assert.False((vacuum with { Door = OpenDoor.Atmospheric }).Allows(true,K.LoadLockSlot,K.ChamberSlot));
    }

    [Fact]
    public void TwoArmsMoveEachWaferOnlyThroughPermittedBoundaries()
    {
        using var fixture = new IntegrationFixture();
        using var s = ProductionSessions.Create(Config,fixture.At("route.jsonl"));
        var path = new List<K>();
        var pressures = new List<Pressure>();
        while (s.Advance(new(1500),true) is { } record)
        {
            if (s.QueryState().State.Get("equipment/etch-a") == null) continue;
            var tool = Tool(s);
            var env = tool.Environment!;
            var arm = tool.Robots.SingleOrDefault(r => r.Transfer != null);
            if (arm?.Transfer is { } t)
            {
                var mat = Read<MaterialState>(s,MaterialModule.StateKey);
                Assert.True(env.Matches(arm.Definition,t));
                Assert.False(env.Matches(arm.Definition,t with { OperationId = "stale" }));
                Assert.False(env.CanCycleTo(Pressure.Pumping));
                Assert.Equal(t.Effector,mat.FindWafer(t.Wafer)!.Location);
                Assert.Equal(t.ReservationId,Assert.Single(mat.WaferReservations).Id);
                Assert.DoesNotContain(mat.Wafers,w => w.Location == t.Destination);
            }
            else
            {
                Assert.Null(env.Permit);
                Assert.Equal(OpenDoor.Neither, env.Door);
            }
            if (env.Pressure is Pressure.Pumping or Pressure.Venting)
            {
                Assert.Null(arm);
                Assert.Single(Read<MaterialState>(s,MaterialModule.StateKey).Wafers.Where(w=>w.Location.Kind==K.LoadLockSlot));
            }
            if (pressures.LastOrDefault() != env.Pressure) pressures.Add(env.Pressure);
            foreach (var fact in record.Facts.Where(f=>f.Type==EquipmentFacts.WaferTransferCompleted))
                path.Add(CanonicalJson.Deserialize<RobotChanged>(fact.Payload).CompletedTransfer!.Destination.Kind);
        }
        Assert.Equal(Enumerable.Range(0,2).SelectMany(_=>new[]{K.BufferSlot,K.AlignerSlot,K.LoadLockSlot,
            K.ChamberSlot,K.LoadLockSlot,K.BufferSlot,K.CarrierSlot}),path);
        Assert.Equal(Enumerable.Range(0,2).SelectMany(_=>new[]{Pressure.Pumping,Pressure.Vacuum,Pressure.Venting,Pressure.Atmosphere}),pressures);
        Assert.Equal(LotState.Completed,Read<MesState>(s,MesModule.StateKey).Lots.Single().Status);
        var def = Tool(s).Definition;
        Assert.NotNull(EquipmentModule.Validate(def with { Robots = [def.Robots[0]] }));
        Assert.NotNull(EquipmentModule.Validate(def with { Robots = [..def.Robots.Select(r=>r with {Vacuum=true})] }));
        Assert.NotNull(EquipmentModule.Validate(def with { Modules = [..def.Modules.Select(m=>m with {Capacity=2})] }));
    }

    [Theory]
    [InlineData(42)]
    [InlineData(84)]
    [InlineData(97)]
    [InlineData(114)]
    [InlineData(123)]
    [InlineData(124)]
    [InlineData(125)]
    [InlineData(131)]
    [InlineData(158)]
    [InlineData(206)]
    [InlineData(223)]
    [InlineData(240)]
    public void FaultPreservesCustodyUntilVerifiedAndRestoresExactly(long at) => VerifyWindow(at,false);

    [Theory]
    [InlineData(42)]
    [InlineData(84)]
    [InlineData(97)]
    [InlineData(114)]
    [InlineData(123)]
    [InlineData(124)]
    [InlineData(125)]
    [InlineData(131)]
    [InlineData(158)]
    [InlineData(206)]
    [InlineData(223)]
    [InlineData(240)]
    public void ChamberAudit(long at) => VerifyWindow(at,true);

    [Theory]
    [InlineData(123)]
    [InlineData(124)]
    [InlineData(125)]
    public void ScheduledBoundaryFault(long at)
    {
        using var f=new IntegrationFixture();
        var c=Config;
        using var s=ProductionSessions.Create(c,f.At("boundary.jsonl"));
        s.RunThroughTime(new(100));
        void Submit(string action,object payload)
        {
            var cmd=LiveOperations.Build(c,s.QueryState(),"boundary/"+action,action,
                JsonSerializer.SerializeToElement(payload),"reviewer","Checked");
            s.Submit(cmd);
            CommitRecord? record;
            do{record=s.RunNext();Assert.NotNull(record);}while(record.Trigger?.Command.CommandId!=cmd.CommandId);
            Assert.True(record.Outcome!=CommitOutcome.Rejected,record.Reason);
        }
        Submit("equipment-fault",new {equipmentId="etch-a",trigger="atTime",atUs=at});
        s.RunThroughTime(new(at+5));
        var incident=Tool(s).FaultHistory!.Value.Last();
        Assert.NotNull(Read<EquipmentJobs>(s,"device-jobs/etch-a").Active);
        Submit("ack-fault",new {equipmentId="etch-a",faultId=incident.Id,version=incident.Version,confirmed=true});
        Submit("clear-fault",new {equipmentId="etch-a",faultId=incident.Id,version=incident.Version+1,confirmed=true});
        s.Resume();
        Assert.Equal(LotState.Completed,Read<MesState>(s,MesModule.StateKey).Lots.Single().Status);
        Assert.Empty(Read<MaterialState>(s,MaterialModule.StateKey).WaferReservations);
    }

    private static void VerifyWindow(long at,bool chamber)
    {
        using var fixture = new IntegrationFixture();
        var config = Config;
        var log = fixture.At("live.jsonl");
        var copy = fixture.At("fork.jsonl");
        var snapshot = fixture.At("hold.json");
        void Send(IProductionSession s,string action,bool reject=false)
        {
            var f = Tool(s).FaultHistory?.LastOrDefault();
            var data = chamber
                ? JsonSerializer.SerializeToElement(new {equipmentId="etch-a",chamberId="ch-a",faultId=f?.Id,version=f?.Version,confirmed=true})
                : JsonSerializer.SerializeToElement(new {equipmentId="etch-a",faultId=f?.Id,version=f?.Version,confirmed=true});
            var command = LiveOperations.Build(config,s.QueryState(),"live/"+s.QueryState().CommitSequence,action,data,"operator","Checked custody");
            s.Submit(command);
            CommitRecord? result;
            do { result=s.RunNext(); Assert.NotNull(result); }
            while(result.Trigger?.Command.CommandId!=command.CommandId);
            Assert.Equal(reject,result.Outcome==CommitOutcome.Rejected);
            if(reject) Assert.Empty(result.Facts);
        }
        void Finish(IProductionSession s)
        {
            var env = Tool(s).Environment!;
            var ledger = s.QueryState().State.Get(MaterialModule.StateKey)!.Value.GetRawText();
            if(env.Permit!=null)
                Assert.True(Tool(s).Robots.Single(r=>r.Transfer!=null).Transfer!.CustodyUnverified);
            Send(s,"clear-fault",true);
            s.RunThroughTime(new(at+50));
            Assert.Equal(env,Tool(s).Environment);
            Assert.Equal(ledger,s.QueryState().State.Get(MaterialModule.StateKey)!.Value.GetRawText());
            Send(s,"ack-fault");
            Send(s,"clear-fault");
            s.Resume();
            Assert.Equal(LotState.Completed,Read<MesState>(s,MesModule.StateKey).Lots.Single().Status);
            Assert.Null(Tool(s).Environment!.Permit);
            var mat=Read<MaterialState>(s,MaterialModule.StateKey);
            Assert.Empty(mat.WaferReservations);
            Assert.Equal(5,mat.FindWafer(new("wafer-a"))!.Location.Slot);
            Assert.Equal(7,mat.FindWafer(new("wafer-a-second"))!.Location.Slot);
        }
        using(var s=ProductionSessions.Create(config,log))
        {
            s.RunThroughTime(new(at));
            Send(s,chamber?"chamber-fault":"equipment-fault");
            var tool = Tool(s);
            Assert.Equal(chamber?"ch-a":null,tool.FaultHistory!.Value.Last().Chamber?.Value);
            var active=Read<EquipmentJobs>(s,"device-jobs/etch-a").Active!;
            Assert.True(active.Stage?.IsPaused == true || tool.Robots.Any(r=>r.Transfer?.IsPaused==true) ||
                tool.Chambers.Any(c=>c.Work?.IsPaused==true));
            s.Save(snapshot);
            File.Copy(log,copy);
            Finish(s);
        }
        using(var fork=ProductionSessions.RestoreInteractive(config,copy,snapshot)) Finish(fork);
        Assert.Equal(File.ReadAllBytes(log),File.ReadAllBytes(copy));
    }

    [Theory]
    [InlineData(84,true)]
    [InlineData(131,false)]
    [InlineData(158,true)]
    [InlineData(223,false)]
    public void LastBlockerResumesOnlyOnce(long at,bool chamberFirst)
    {
        using var fixture = new IntegrationFixture();
        var config=Config;
        using var s=ProductionSessions.Create(config,fixture.At("multi.jsonl"));
        s.RunThroughTime(new(at));
        CommitRecord Submit(string action,object payload)
        {
            var cmd=LiveOperations.Build(config,s.QueryState(),"live/"+s.QueryState().CommitSequence,
                action,JsonSerializer.SerializeToElement(payload),"operator","Inspection");
            s.Submit(cmd);
            CommitRecord? r;
            do { r=s.RunNext(); Assert.NotNull(r); } while(r.Trigger?.Command.CommandId!=cmd.CommandId);
            Assert.True(r.Outcome!=CommitOutcome.Rejected,r.Reason);
            return r;
        }
        void Clear(bool chamber)
        {
            var fault=Tool(s).FaultHistory!.Value.Single(f=>f.ClearedAt==null && (f.Chamber!=null)==chamber);
            foreach(var action in new[]{"ack-fault","clear-fault"})
            {
                var latest=Tool(s).FaultHistory!.Value.Single(f=>f.Id==fault.Id);
                Submit(action,new {equipmentId="etch-a",faultId=fault.Id,version=latest.Version,confirmed=true});
            }
        }
        var target=new {equipmentId="etch-a"};
        Submit("equipment-fault",target);
        Submit("chamber-fault",new {target.equipmentId,chamberId="ch-a"});
        var held=Tool(s).Environment;
        var before=s.QueryState().State.Get(MaterialModule.StateKey)!.Value.GetRawText();
        Clear(chamberFirst);
        s.RunThroughTime(new(at+30));
        Assert.Equal(held,Tool(s).Environment);
        Assert.Equal(before,s.QueryState().State.Get(MaterialModule.StateKey)!.Value.GetRawText());
        Submit("maintenance-on",target);
        Submit("equipment-local",target);
        Clear(!chamberFirst);
        Submit("maintenance-off",target);
        s.RunThroughTime(new(at+40));
        Assert.Equal(before,s.QueryState().State.Get(MaterialModule.StateKey)!.Value.GetRawText());
        Submit("equipment-remote",target);
        Assert.DoesNotContain(Tool(s).Robots,r=>r.Transfer?.IsPaused==true);
        Submit("equipment-fault",target);
        Clear(false);
        s.Resume();
        Assert.Equal(LotState.Completed,Read<MesState>(s,MesModule.StateKey).Lots.Single().Status);
        Assert.Empty(Read<MaterialState>(s,MaterialModule.StateKey).WaferReservations);
    }

    [Fact]
    public void DurationBoundary()
    {
        Assert.Throws<ArgumentOutOfRangeException>(()=>new SimDuration(-1));
        Assert.Equal(new SimTime(42),new SimTime(42)+new SimDuration(0));
        Assert.Throws<OverflowException>(()=>new SimTime(long.MaxValue)+new SimDuration(1));
    }
}
