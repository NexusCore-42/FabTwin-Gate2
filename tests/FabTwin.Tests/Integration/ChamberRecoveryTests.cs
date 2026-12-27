using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed partial class ChamberRecoveryTests
{
    private static Gate3bScenarioConfiguration Interior => Gate3bScenarioConfiguration.Load(
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3d_internal_transfer.yaml"));

    internal sealed class EvidenceView(SimulationCheckpoint snapshot, MaterialState material) : IReadView
    {
        public SimTime Now => snapshot.Now;
        public long StateVersion => snapshot.StateVersion;
        public JsonElement? Get(string key) => key == MaterialModule.StateKey
            ? JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(material)) : snapshot.State.Get(key);
    }

    internal sealed class RecoveryProposal : ITransitionDraft
    {
        public List<FactDraft> Facts { get; } = [];
        public List<CommandEnvelope> Scheduled { get; } = [];
        public void Publish(FactDraft fact) => Facts.Add(fact);
        public void Schedule(CommandEnvelope command) => Scheduled.Add(command);
        public void ScheduleAt(CommandEnvelope command, SimTime due) => Schedule(command);
        public void ScheduleAfter(CommandEnvelope command, SimDuration delay) => Schedule(command);
        public void Cancel(string commandId) => throw new InvalidOperationException(commandId);
        public ulong NextRandom(string stream) => throw new InvalidOperationException(stream);
        public string? Rejection { get; private set; }
        public void Reject(string reason) => Rejection = reason;
    }

    private static CommandEnvelope Build(IProductionSession session, Gate3bScenarioConfiguration config, string action, object data)
    {
        var state = session.QueryState();
        if (action is "equipment-recover" or "chamber-recover")
        {
            var chamber = action == "chamber-recover" ? "ch-a" : null;
            var incident = Read<EquipmentState>(session, "equipment/etch-a").FaultHistory!.Value
                .Single(f => f.ClearedAt == null && f.Chamber?.Value == chamber);
            data = chamber == null
                ? new { equipmentId = "etch-a", faultId = incident.Id, version = incident.Version, confirmed = true }
                : new { equipmentId = "etch-a", chamberId = chamber, faultId = incident.Id, version = incident.Version, confirmed = true };
        }
        return LiveOperations.Build(config, state, $"live/{state.CommitSequence}", action,
            JsonSerializer.SerializeToElement(data), "operator-1", "test disturbance");
    }

    private static void Act(IProductionSession session, Gate3bScenarioConfiguration config, string action, object data)
    {
        var command = Build(session, config, action, data);
        session.Submit(command);
        CommitRecord? record;
        do
        {
            record = session.RunNext();
            Assert.NotNull(record);
        } while (record.Trigger?.Command.CommandId != command.CommandId);
        Assert.True(record.Outcome != CommitOutcome.Rejected, record.Reason);
    }

    private static T Read<T>(IProductionSession session, string key) =>
        CanonicalJson.Deserialize<T>(session.QueryState().State.Get(key)!.Value);

    [Theory]
    [InlineData("valid")]
    [InlineData("slot-2")]
    [InlineData("duplicate")]
    [InlineData("other-chamber")]
    public void AuditChamberRecovery(string evidence)
    {
        using var fixture = new IntegrationFixture();
        var config = Interior;
        using var session = ProductionSessions.Create(config, fixture.At("chamber-evidence.jsonl"));
        session.RunThroughTime(new(140));
        var tool = new { equipmentId = "etch-a" };
        Act(session, config, "equipment-fault", tool);
        var current = Read<MaterialState>(session, MaterialModule.StateKey);
        var wafer = current.FindWafer(new("wafer-a"))!;
        var second = current.FindWafer(new("wafer-a-second"))!;
        Assert.Equal("ch-a", wafer.Location.Position);
        Assert.Equal(1, wafer.Location.Slot);
        var changed = evidence == "duplicate" ? second : wafer;
        var loc = evidence switch {
            "slot-2" => wafer.Location with { Slot = 2 },
            "other-chamber" => wafer.Location with { Position = "ch-b" },
            _ => wafer.Location
        };
        var observed = current with { Wafers = current.Wafers.Replace(changed, changed with { Location = loc }) };
        var proposal = new RecoveryProposal();
        var command = Build(session, config, "equipment-recover", tool);
        var handler = new EquipmentModule(new MaterialModule(), null, null, productionMode: true).Handlers[EquipmentCommands.Recover];
        handler.Plan(command, new EvidenceView(session.QueryState(), observed), proposal);
        var details = $"rejection={proposal.Rejection}, facts={string.Join(",",proposal.Facts.Select(f=>f.Type))}, scheduled={string.Join(",",proposal.Scheduled.Select(c=>c.Type))}";
        if(evidence=="valid") Assert.True(proposal.Scheduled.Any(), details);
        else Assert.True(!string.IsNullOrEmpty(proposal.Rejection) && !proposal.Scheduled.Any() && !proposal.Facts.Any(),details);
    }
    [Theory]
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("capacity")]
    [InlineData("wrong-owner")]
    [InlineData("missing-id")]
    [InlineData("duplicate-id")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("reservation")]
    [InlineData("terminated")]
    [InlineData("wrong-carrier")]
    [InlineData("slot-map")]
    [InlineData("unexpected-slot")]
    [InlineData("missing-slot")]
    [InlineData("unknown-result")]
    [InlineData("missing-result")]
    [InlineData("maintenance-off")]
    [InlineData("equipment-remote")]
    [InlineData("chamber-recover")]
    public void ContradictoryEvidenceRejectsBeforeAnyMutation(string fault)
    {
        using var fixture = new IntegrationFixture();
        var config = Interior;
        using var session = ProductionSessions.Create(config, fixture.At("evidence.jsonl"));
        session.RunThroughTime(new(fault.EndsWith("-result", StringComparison.Ordinal) ? 360 : 140));
        var target = new { equipmentId = "etch-a", chamberId = "ch-a" };
        var chamberFault = fault == "chamber-recover";
        Act(session, config, chamberFault ? "chamber-fault" : "equipment-fault", target);
        var action = chamberFault ? "chamber-recover" : "equipment-recover";
        if (fault is "maintenance-off" or "equipment-remote")
        {
            Act(session, config, fault == "maintenance-off" ? "maintenance-on" : "equipment-local", target);
            Act(session, config, action, target);
            action = fault;
        }
        var clock = session.QueryState();
        var hash = CanonicalJson.Hash(clock);
        const string toolKey = "equipment/etch-a", jobKey = "device-jobs/etch-a";
        var tool = Read<EquipmentState>(session, toolKey);
        var chamber = Assert.Single(tool.Chambers);
        var work = chamber.Work!;
        Assert.True(work.IsPaused);
        var jobs = Read<EquipmentJobs>(session, jobKey);
        var material = Read<MaterialState>(session, MaterialModule.StateKey);
        var first = material.FindWafer(Assert.Single(work.Wafers))!;
        var second = material.FindWafer(new("wafer-a-second"))!;
        var state = clock.State;
        static JsonElement Encode<T>(T item) => JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(item));
        void Move(WaferRecord wafer, WaferLocation location) =>
            material = material with { Wafers = material.Wafers.Replace(wafer, wafer with { Location = location }) };
        switch (fault)
        {
            case "zero": Move(first, first.Location with { Slot = 0 }); break;
            case "negative": Move(first, first.Location with { Slot = -1 }); break;
            case "wrong-owner": Move(first, first.Location with { Owner = "etch-b" }); break;
            case "missing-id": work = work with { Wafers = [new("absent")] }; break;
            case "capacity": work = work with { Wafers = [first.Id,second.Id] }; break;
            case "duplicate-id":
            case "extra":
            case "missing":
                var def = chamber.Definition with { Capacity = 2 };
                chamber = chamber with { Definition = def };
                tool = tool with { Definition = tool.Definition with { Chambers = [def] } };
                var slot = first.Location with { Slot = 2 };
                material = material with { EquipmentPositions = material.EquipmentPositions.Add(slot) };
                if (fault=="extra") Move(second,slot);
                else work = work with { Wafers = [first.Id, fault=="missing" ? second.Id : first.Id] };
                break;
            case "reservation":
                material = material with { WaferReservations = [new("collision",second.Id,first.Location)] };
                break;
            case "wrong-carrier":
                var a = material.FindCarrier(new("foup-a"))!;
                var b = material.FindCarrier(new("foup-b"))!;
                material = material with { Carriers = [a with { Location=b.Location },b with { Location=a.Location }] };
                break;
            case "slot-map": Move(second, second.Location with { Slot=8 }); break;
            case "unexpected-slot":
                material = material with { Wafers = material.Wafers.Add(new(new("extra"),second.Location with { Slot=9 })) };
                break;
            case "missing-slot": material = material with { Wafers=material.Wafers.Remove(second) }; break;
            case "terminated":
                jobs = jobs with { ControlJobs=[Assert.Single(jobs.ControlJobs) with { Status=ControlJobStatus.Aborted }] };
                break;
            case "unknown-result":
            case "missing-result":
                var process = Assert.Single(jobs.ProcessJobs);
                Assert.Single(process.Processed);
                jobs = jobs with { ProcessJobs=[fault=="unknown-result"
                    ? process with { Interrupted=[first.Id] }
                    : process with { ProcessingRuns=[], Processed=[] }] };
                break;
            default: Move(first, first.Location with { Slot=2 }); break;
        }
        tool = tool with { Chambers=[chamber with { Work=work }] };
        state = state.Set(toolKey, Encode(tool)).Set(jobKey, Encode(jobs));
        var command = Build(session, config, action, target);
        var proposal = new RecoveryProposal();
        var handler = new EquipmentModule(new MaterialModule(), null, null, productionMode:true).Handlers[command.Type];
        handler.Plan(command,new EvidenceView(clock with { State=state },material),proposal);
        Assert.Contains("Engineering review",proposal.Rejection);
        Assert.Empty(proposal.Facts);
        Assert.Empty(proposal.Scheduled);
        Assert.Equal(hash,CanonicalJson.Hash(session.QueryState()));
    }

    [Fact]
    public void ClearingEquipmentCannotResumeWhileChamberRemainsBlocked()
    {
        using var fixture = new IntegrationFixture();
        var config = Interior;
        using var session = ProductionSessions.Create(config, fixture.At("blocked.jsonl"));
        session.RunThroughTime(new(140));
        var target = new { equipmentId="etch-a",chamberId="ch-a" };
        Act(session,config,"equipment-fault",target);
        Act(session,config,"chamber-fault",target);
        Act(session,config,"equipment-recover",target);
        Assert.True(Read<EquipmentState>(session,"equipment/etch-a").Chambers[0].Work!.IsPaused);
        Act(session,config,"chamber-recover",target);
        Assert.False(Read<EquipmentState>(session,"equipment/etch-a").Chambers[0].Work!.IsPaused);
    }
    [Theory]
    [InlineData("batch")]
    [InlineData("other-device")]
    [InlineData("other-module")]
    public void DistinctAddressesAreIndependent(string mode)
    {
        using var fixture = new IntegrationFixture();
        var config = Interior;
        using var session = ProductionSessions.Create(config,fixture.At("scope.jsonl"));
        session.RunThroughTime(new(140));
        var target = new { equipmentId="etch-a" };
        Act(session,config,"equipment-fault",target);
        var clock = session.QueryState();
        var state = clock.State;
        var tool = Read<EquipmentState>(session,"equipment/etch-a");
        var chamber = tool.Chambers[0];
        var material = Read<MaterialState>(session,MaterialModule.StateKey);
        var first = material.FindWafer(new("wafer-a"))!;
        var second = material.FindWafer(new("wafer-a-second"))!;
        var slot = mode switch
        {
            "batch" => first.Location with { Slot=2 },
            "other-device" => first.Location with { Owner="etch-b" },
            _ => first.Location with { Position="ch-b" }
        };
        material = material with { EquipmentPositions = material.EquipmentPositions.Add(slot) };
        static JsonElement Encode<T>(T data) => JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(data));
        if (mode=="batch")
        {
            var def = chamber.Definition with { Capacity=2 };
            var work = chamber.Work! with { Wafers=[first.Id,second.Id] };
            tool = tool with { Definition=tool.Definition with { Chambers=[def] },
                Chambers=[chamber with { Definition=def, Work=work }] };
            material = material with { Wafers=material.Wafers.Replace(second,second with { Location=slot }) };
            var batch = new BatchRun("test",def.Id,work.RecipeId,[new("foup-a")],
                [new(first.Id,new(WaferLocationKind.CarrierSlot,"foup-a","",5),first.Location),
                 new(second.Id,second.Location,slot)],SpecialRunStatus.Running,clock.Now);
            state = state.Remove("device-jobs/etch-a").Set("equipment/etch-a",Encode(tool))
                .Set(BehaviorState.Key(tool.Definition.Id),Encode(BehaviorState.Empty with { Batches=[batch] }));
        }
        else material = material with { Wafers=material.Wafers.Add(new(new("independent"),slot)) };
        var proposal = new RecoveryProposal();
        var command = Build(session,config,"equipment-recover",target);
        new EquipmentModule(new MaterialModule(),null,null,productionMode:true).Handlers[command.Type]
            .Plan(command,new EvidenceView(clock with { State=state },material),proposal);
        Assert.Null(proposal.Rejection);
        Assert.Contains(proposal.Scheduled,c=>c.Type==EquipmentCommands.Finish);
    }
}
