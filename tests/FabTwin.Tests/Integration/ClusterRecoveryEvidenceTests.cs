using System.Text.Json;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using Xunit;
using K = FabTwin.Contracts.Gate2.WaferLocationKind;

namespace FabTwin.Tests.Integration;

// Reproduce the independent review using the real production planner against a
// detached view. No corrupt evidence can enter the running simulation.
public sealed partial class ChamberRecoveryTests
{
    [Theory]
    [InlineData("valid",84)]
    [InlineData("valid",114)]
    [InlineData("valid",131)]
    [InlineData("missing-reservation",131)]
    [InlineData("wrong-phase",131)]
    [InlineData("align-buffer",84)]
    [InlineData("wrong-dwell",114)]
    [InlineData("unpaused-only",131)]
    [InlineData("lost-pause",131)]
    [InlineData("foreign-source",131)]
    public void GateAudit(string mode, int at) => Inspect(mode, at);

    [Theory]
    [InlineData("valid",42)]
    [InlineData("valid",97)]
    [InlineData("atmosphere-chamber",97)]
    [InlineData("foreign-destination",131)]
    [InlineData("missing-module",131)]
    [InlineData("zero",131)]
    [InlineData("capacity",131)]
    [InlineData("robot",131)]
    [InlineData("effector",131)]
    [InlineData("vacuum-foup",131)]
    [InlineData("wrong-wafer",131)]
    [InlineData("operation",131)]
    [InlineData("permit",131)]
    [InlineData("door",131)]
    [InlineData("pressure",131)]
    [InlineData("unregistered",131)]
    [InlineData("identical",131)]
    [InlineData("source-only",131)]
    [InlineData("destination-only",131)]
    [InlineData("valid",265)]
    [InlineData("wrong-carrier",265)]
    [InlineData("wrong-slot",265)]
    public void TransferTopology(string mode,int at) => Inspect(mode,at);

    [Theory]
    [InlineData("lock",84)]
    [InlineData("chamber",84)]
    [InlineData("foreign",84)]
    [InlineData("unknown",84)]
    [InlineData("slot",84)]
    [InlineData("duplicate",84)]
    [InlineData("stage-wafer",84)]
    [InlineData("buffer",114)]
    [InlineData("atmosphere",114)]
    [InlineData("door",114)]
    [InlineData("valid",223)]
    [InlineData("chamber",223)]
    [InlineData("vacuum",223)]
    [InlineData("reserved",223)]
    [InlineData("valid",97)]
    public void StageInvariants(string mode,int at) => Inspect(mode,at);

    [Theory]
    [InlineData("wrong-dwell",84)]
    [InlineData("stage-duration",84)]
    [InlineData("wrong-dwell",223)]
    [InlineData("duplicate-lease",131)]
    [InlineData("lease-to",131)]
    [InlineData("lease-wafer",131)]
    [InlineData("wafer-version",131)]
    [InlineData("stale",131)]
    [InlineData("duration",131)]
    [InlineData("custody",131)]
    [InlineData("conflicting",131)]
    [InlineData("due",131)]
    [InlineData("stage-version",114)]
    public void RecoveryConsistency(string mode,int at) => Inspect(mode,at);

    private static void Inspect(string mode, int at)
    {
        using var fixture = new IntegrationFixture();
        var config = Gate3bScenarioConfiguration.Load(Path.Combine(IntegrationFixture.RepositoryRoot,
            "scenarios","acceptance","gate3d2_cluster.yaml"));
        using var session = ProductionSessions.Create(config,fixture.At("audit.jsonl"));
        session.RunThroughTime(new(at));
        const string equipment = "equipment/etch-a", jobs = "device-jobs/etch-a";
        var target = new { equipmentId = "etch-a" };
        Act(session,config,"equipment-fault",target);
        var incident = Read<EquipmentState>(session,equipment).FaultHistory!.Value.Last();
        Act(session,config,"ack-fault",new { target.equipmentId, faultId=incident.Id, version=incident.Version, confirmed=true });
        var clock = session.QueryState();
        var tool = Read<EquipmentState>(session,equipment);
        var book = Read<EquipmentJobs>(session,jobs);
        var material = Read<MaterialState>(session,MaterialModule.StateKey);
        var active = book.Active!;
        var env = tool.Environment!;
        var wafer = material.FindWafer(new("wafer-a"))!;
        if (mode == "wrong-phase") active = active with { Phase = JobPhase.Vent };
        if (active.Stage is { } stage)
        {
            Assert.True(stage.IsPaused);
            if (mode == "align-buffer")
            {
                Assert.Equal(JobPhase.Align,active.Phase);
                var slot = material.EquipmentPositions.First(p=>p.Kind==K.BufferSlot && p.Owner=="etch-a");
                material = material with { Wafers = material.Wafers.Replace(wafer,wafer with { Location=slot }) };
                stage = stage with { Location=slot };
            }
            var changed = mode switch
            {
                "lock" => material.EquipmentPositions.First(p=>p.Owner=="etch-a" && p.Kind==K.LoadLockSlot),
                "chamber" => material.EquipmentPositions.First(p=>p.Owner=="etch-a" && p.Kind==K.ChamberSlot),
                "buffer" => material.EquipmentPositions.First(p=>p.Owner=="etch-a" && p.Kind==K.BufferSlot),
                "foreign" => stage.Location with { Owner="etch-b" },
                "unknown" => stage.Location with { Position="unknown" },
                "slot" => stage.Location with { Slot=99 },
                _ => stage.Location
            };
            if(changed!=stage.Location)
            {
                material=material with { Wafers=material.Wafers.Replace(wafer,wafer with { Location=changed }) };
                stage=stage with { Location=changed };
            }
            switch(mode)
            {
                case "stage-version": active=active with { Version=active.Version-1 }; break;
                case "stage-duration": stage=stage with { Remaining=new(100) }; break;
                case "duplicate": material=material with { Wafers=material.Wafers.Add(new(new("other"),changed)) }; break;
                case "stage-wafer": stage=stage with { Wafer=new("other") }; break;
                case "atmosphere": env=env with { Pressure=Pressure.Atmosphere }; break;
                case "vacuum": env=env with { Pressure=Pressure.Vacuum }; break;
                case "door": env=env with { Door=OpenDoor.Vacuum }; break;
                case "reserved": material=material with { WaferReservations=[new("conflict",new("other"),changed)] }; break;
            }
            if (mode == "wrong-dwell") stage = stage with { IsPaused=false };
            active = active with { Stage=stage };
        }
        if (tool.Robots.SingleOrDefault(r=>r.Transfer!=null) is { } arm)
        {
            var transfer = arm.Transfer!;
            Assert.True(transfer.IsPaused);
            var sourceSlot=transfer.Source!;
            var to=transfer.Destination;
            var lease=material.WaferReservations.Single();
            switch(mode)
            {
                case "missing-module": sourceSlot=sourceSlot with { Position="unknown" }; break;
                case "zero": sourceSlot=sourceSlot with { Slot=0 }; break;
                case "capacity": sourceSlot=sourceSlot with { Slot=2 }; break;
                case "foreign-destination": to=to with { Owner="etch-b" }; break;
                case "wrong-carrier": to=to with { Owner="foup-b" }; break;
                case "wrong-slot": to=to with { Slot=10 }; break;
                case "atmosphere-chamber": to=new(K.ChamberSlot,"etch-a","ch-a",1); break;
                case "vacuum-foup": to=new(K.CarrierSlot,"foup-a","",5); break;
                case "identical": to=sourceSlot; break;
                case "unregistered": material=material with { EquipmentPositions=material.EquipmentPositions.Remove(sourceSlot) }; break;
                case "robot": active=active with { Robot=new("robot-a") }; break;
                case "effector": transfer=transfer with { Effector=transfer.Effector with { Slot=2 } }; break;
                case "operation": active=active with { Operation="other" }; break;
                case "wrong-wafer": transfer=transfer with { Wafer=new("other") }; break;
                case "door": env=env with { Door=OpenDoor.Atmospheric }; break;
                case "pressure": env=env with { Pressure=Pressure.Pumping }; break;
                case "permit": env=env with { Permit=env.Permit! with { ReservationId="old" } }; break;
                case "duplicate-lease": material=material with { WaferReservations=[lease,lease] }; break;
                case "lease-to": material=material with { WaferReservations=[lease with { Destination=sourceSlot }] }; break;
                case "lease-wafer": material=material with { WaferReservations=[lease with { Wafer=new("other") }] }; break;
                case "wafer-version": transfer=transfer with { WaferVersion=0 }; break;
                case "stale": transfer=transfer with { Version=transfer.Version-1 }; break;
                case "duration": transfer=transfer with { Remaining=new(99) }; break;
                case "due": transfer=transfer with { Due=new(10000) }; break;
                case "custody": transfer=transfer with { CustodyUnverified=false }; break;
                case "conflicting": material=material with { Wafers=material.Wafers.Add(new(new("other"),wafer.Location)) }; break;
            }
            if(sourceSlot!=transfer.Source || to!=transfer.Destination)
            {
                transfer=transfer with { Source=sourceSlot,Destination=to };
                env=env with { Permit=env.Permit! with { Source=sourceSlot,Destination=to } };
                material=material with { WaferReservations=[lease with { Destination=to }] };
            }
            if(mode=="source-only") transfer=transfer with { Source=sourceSlot with { Owner="etch-b" } };
            if(mode=="destination-only") transfer=transfer with { Destination=to with { Owner="etch-b" } };
            if (mode is "missing-reservation" or "lost-pause") material = material with { WaferReservations=[] };
            if (mode is "unpaused-only" or "lost-pause") transfer = transfer with { IsPaused=false };
            if (mode == "foreign-source")
            {
                var source = transfer.Source! with { Owner="etch-b" };
                transfer = transfer with { Source=source };
                env = env with { Permit=env.Permit! with { Source=source } };
            }
            tool = tool with { Robots=tool.Robots.Replace(arm,arm with { Transfer=transfer }) };
        }
        static JsonElement Encode<T>(T value) => JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(value));
        var state = clock.State.Set(equipment,Encode(tool with { Environment=env })).Set(jobs,Encode(book with { Active=active }));
        var view = new EvidenceView(clock with { State=state },material);
        var cmd = Build(session,config,"equipment-recover",target);
        var proposal = new RecoveryProposal();
        new EquipmentModule(new MaterialModule(),null,null,productionMode:true).Handlers[cmd.Type].Plan(cmd,view,proposal);
        Assert.Equal(CanonicalJson.Hash(clock),CanonicalJson.Hash(session.QueryState()));
        if (mode=="valid")
        {
            Assert.Null(proposal.Rejection);
            Assert.NotEmpty(proposal.Scheduled);
        }
        else
        {
            Assert.True(!string.IsNullOrWhiteSpace(proposal.Rejection),
                $"facts={string.Join(',',proposal.Facts.Select(f=>f.Type))} scheduled={string.Join(',',proposal.Scheduled.Select(c=>c.Type))}");
            if (mode=="lost-pause") Assert.Contains("RESERVATION_MISSING",proposal.Rejection);
            Assert.Empty(proposal.Facts);
            Assert.Empty(proposal.Scheduled);
        }
    }
}
