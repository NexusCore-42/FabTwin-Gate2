using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class LiveOperationsTests
{
    private static Gate3bScenarioConfiguration Single => Gate3bScenarioConfiguration.Load(
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3b_single_lot.yaml"));

    private static CommandEnvelope Build(IProductionSession session, Gate3bScenarioConfiguration config, string action, object data)
    {
        var state = session.QueryState();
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

    private static object Lot(string id, string product = "product-a", int quantity = 2, bool autoRelease = false) =>
        new { lotId = id, product, routeId = "route-a", routeRevision = 1, carrierId = "foup-a", quantity, autoRelease };

    [Fact]
    public void ExactTimeBetweenEventsCommitsClockWithoutExecutingTheNextRelease()
    {
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(Single, fixture.At("exact.jsonl"));
        session.RunUntil(new(4));
        var before = session.QueryState();
        Assert.True(before.Now.Microseconds < 4);
        session.RunThroughTime(new(4));
        var after = session.QueryState();
        Assert.Equal(4, after.Now.Microseconds);
        Assert.Equal(before.CommitSequence + 1, after.CommitSequence);
        Assert.Equal(CommitKind.Clock, session.LastCommit!.Kind);
        Assert.Equal(CanonicalJson.Hash(before.State), CanonicalJson.Hash(after.State));
        Assert.Equal(before.Pending.Length, after.Pending.Length);
        session.RunThroughTime(new(4));
        Assert.Equal(after.CommitSequence, session.QueryState().CommitSequence);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.RunThroughTime(new(long.MaxValue)));
        Assert.NotNull(session.RunNext());
        Assert.Equal(5, session.QueryState().Now.Microseconds);
    }

    [Fact]
    public void ExternalAdmissionRequiresAnAvailableBayAndMatchingJournalEvidence()
    {
        var scenario = LiveOperations.Manual(Single);
        using var fixture = new IntegrationFixture();
        var path = fixture.At("external.jsonl");
        SimulationCheckpoint end;
        using (var session = ProductionSessions.Create(scenario, path))
        {
            session.RunUntil(default);
            var receiving = new { owner = "stock", slot = 2, quantity = 2, carrierId = "external" };
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "admit-material", receiving with { slot = 1 }));
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "admit-material", receiving with { quantity = 26 }));
            var forged = Build(session, scenario, "admit-material", receiving) with { Source = "unrelated" };
            session.Submit(forged);
            Assert.Equal(CommitOutcome.Rejected, session.RunNext()!.Outcome);
            Assert.Null(Read<MaterialState>(session, MaterialModule.StateKey).FindCarrier(new("external")));
            Act(session, scenario, "admit-material", receiving);
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "admit-material", receiving));
            Act(session, scenario, "create-lot", new
            {
                lotId = "incoming", product = "product-a", routeId = "route-a", routeRevision = 1,
                carrierId = receiving.carrierId, quantity = 2, autoRelease = true
            });
            end = session.Resume();
            var ledger = Read<MaterialState>(session, MaterialModule.StateKey);
            Assert.Equal(5, ledger.Wafers.Length);
            Assert.Equal(3, ledger.Carriers.Length);
            Assert.Equal(LotState.Completed, Assert.Single(Read<MesState>(session, MesModule.StateKey).Lots).Status);
        }
        var audit = new Gate3bAudit();
        var tampered = new Gate3bAudit();
        var replay = ProductionSessions.Inspect(path, end.CommitSequence, (record, state) =>
        {
            audit.Observe(record, state);
            tampered.Observe(record.Facts.Any(f => f.Type == MaterialModule.AdmissionFact)
                ? record with { Trigger = null } : record, state);
        });
        Assert.Equal(CanonicalJson.Hash(end), CanonicalJson.Hash(replay));
        Assert.True(audit.Passed);
        Assert.False(tampered.Passed);
        Assert.Contains("INV-C09", JsonSerializer.Serialize(tampered.InvariantReport));
    }

    [Fact]
    public void ManualTransportSharesMcsReservationsAndBlocksLotAdmissionUntilCancelled()
    {
        var scenario = LiveOperations.Manual(Single);
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(scenario, fixture.At("manual.jsonl"));
        session.RunUntil(default);
        Act(session, scenario, "transport", new { owner = "buffer", slot = 1, carrierId = "foup-a" });
        session.RunUntil(default);
        var order = Assert.Single(Read<McsState>(session, McsModule.StateKey).Orders);
        Assert.Null(order.ExecutionId);
        Assert.Throws<ArgumentException>(() => Build(session, scenario, "create-lot", Lot("lot")));
        Act(session, scenario, "cancel-transport", new { orderId = order.OrderId, version = order.Version });
        session.RunUntil(default);
        Assert.Equal(TransportOrderStatus.Cancelled, Assert.Single(Read<McsState>(session, McsModule.StateKey).Orders).Status);
        Act(session, scenario, "transport", new { owner = "stock", slot = 2, carrierId = "foup-a" });
        session.Resume();
        Assert.Equal(TransportOrderStatus.Completed, Read<McsState>(session, McsModule.StateKey).Orders.Last().Status);
        Assert.Equal(2, Read<MaterialState>(session, MaterialModule.StateKey).FindCarrier(new("foup-a"))!.Location.Slot);
    }

    [Fact]
    public void AdmissionUsesExistingStockAndOnlyExplicitReleaseStartsProduction()
    {
        var scenario = LiveOperations.Manual(Single);
        using var fixture = new IntegrationFixture();
        var journal = fixture.At("admission.jsonl");
        SimulationCheckpoint end;
        using (var session = ProductionSessions.Create(scenario, journal))
        {
            session.RunUntil(default);
            var stock = Read<MaterialState>(session, MaterialModule.StateKey);
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "create-lot", Lot("lot", "invalid")));
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "create-lot", Lot("lot", quantity: 3)));
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "create-lot", Lot("etch-a")));
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "mes.configure", new { }));
            Act(session, scenario, "create-lot", Lot("lot"));
            Assert.Throws<ArgumentException>(() => Build(session, scenario, "create-lot", Lot("other")));
            Assert.Null(session.RunNext());
            var created = Assert.Single(Read<MesState>(session, MesModule.StateKey).Lots);
            Assert.Equal(LotState.Created, created.Status);
            Assert.Equal(new[] { 5, 7 }, created.Manifest!.Assignments.Select(a => a.Slot));
            Assert.Equal(CanonicalJson.Hash(stock), CanonicalJson.Hash(Read<MaterialState>(session, MaterialModule.StateKey)));
            Act(session, scenario, "release-lot", new { lotId = "lot", version = created.Version });
            end = session.Resume();
            var state = Read<MesState>(session, MesModule.StateKey);
            Assert.Equal(LotState.Completed, Assert.Single(state.Lots).Status);
            Assert.Equal(2, Assert.Single(state.Visits).Completion!.ProcessedWafers.Length);
            Assert.Equal(2, Read<McsState>(session, McsModule.StateKey).Orders.Length);
        }
        var replay = ProductionSessions.Inspect(journal, end.CommitSequence, (_, _) => { });
        Assert.Equal(CanonicalJson.Hash(end), CanonicalJson.Hash(replay));
    }

    [Theory]
    [InlineData("processingStart", 36)]
    [InlineData("robotTransfer", 34)]
    [InlineData("carrierArrival", 19)]
    [InlineData("hostRequest", 21)]
    [InlineData("ohtPickup", 7)]
    [InlineData("atTime", 40)]
    public void ConditionalFaultSchedulingIsAtomicAndSurvivesRestore(string trigger, long expected)
    {
        var scenario = LiveOperations.Prepare(Single);
        using var fixture = new IntegrationFixture();
        var path = fixture.At("full.jsonl");
        var checkpoint = fixture.At("checkpoint.json");
        var copy = fixture.At("resumed.jsonl");
        using (var session = ProductionSessions.Create(scenario, path))
        {
            session.RunUntil(default);
            Act(session, scenario, trigger == "ohtPickup" ? "oht-fault" : "equipment-fault",
                new { trigger, equipmentId = "etch-a", vehicleId = "oht-a", atUs = 40 });
            session.Save(checkpoint);
            File.Copy(path, copy);
            session.RunUntil(new(43));
        }
        using (var resumed = ProductionSessions.RestoreInteractive(scenario, copy, checkpoint))
            resumed.RunUntil(new(43));
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(copy));
        var records = JsonlJournal.Read(path).Entries.Select(e => e.Record).ToArray();
        var scheduled = Assert.Single(records, r => r.Facts.Any(f => f.Type == "EngineeringFaultScheduled"));
        var fault = Assert.Single(records, r => r.Trigger?.Command.CommandId.StartsWith("fault/live/", StringComparison.Ordinal) == true);
        Assert.Equal(expected, fault.Now.Microseconds);
        Assert.Equal(CommitOutcome.Applied, fault.Outcome);
        Assert.Contains(scheduled.Added, a => a.Command.CommandId == fault.Trigger!.Command.CommandId);
        if (trigger != "atTime")
            Assert.Contains(scheduled.Facts, f => f.Module != "engineering");
    }

    [Theory]
    [InlineData("carrierMismatch")]
    [InlineData("carrierReadFailure")]
    [InlineData("unknownObservation")]
    [InlineData("slotMismatch")]
    public void DisturbedObservationHoldsProductionWithoutMovingStock(string mode)
    {
        var scenario = LiveOperations.Prepare(Single);
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(scenario, fixture.At("observer.jsonl"));
        session.RunUntil(default);
        Act(session, scenario, "link-fault", new { mode });
        session.Resume();
        var mes = Read<MesState>(session, MesModule.StateKey);
        Assert.Equal(LotState.Held, Assert.Single(mes.Lots).Status);
        Assert.Equal(CaseStatus.AwaitingDisposition, Assert.Single(mes.RecoveryCases!.Value).Status);
        Assert.Null(Read<EapState>(session, EapModule.StateKey).PendingFault);
        Assert.Empty(Read<EapState>(session, EapModule.StateKey).Jobs);
        Assert.Equal(2, Read<MaterialState>(session, MaterialModule.StateKey).ReadSlotMap(new("foup-a"))!.Occupied.Length);
    }

    [Theory]
    [InlineData("carrier")]
    [InlineData("equipment")]
    [InlineData("loaded")]
    [InlineData("partial")]
    public void DemonstrationsInterruptTheActualRoute(string id)
    {
        var scenario = LiveOperations.Demo(Single, id);
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(scenario, fixture.At("demo.jsonl"));
        session.RunUntil(new(60));
        if (id == "equipment")
            Act(session, scenario, "chamber-recover", new { equipmentId = "etch-a", chamberId = "ch-a" });
        if (id == "loaded")
        {
            var interrupted = Assert.Single(Read<FleetState>(session, FleetModule.StateKey).Executions);
            Assert.Equal(FleetPhase.RecoveryRequired, interrupted.Phase);
            Assert.Equal(CarrierLocationKind.Oht,
                Read<MaterialState>(session, MaterialModule.StateKey).FindCarrier(interrupted.Demand.Carrier)!.Location.Kind);
            Act(session, scenario, "oht-recover", new { vehicleId = interrupted.VehicleId });
            Act(session, scenario, "recover-transport", new { orderId = interrupted.Demand.OrderId });
        }
        session.Resume();
        var mes = Read<MesState>(session, MesModule.StateKey);
        Assert.Equal(id is "equipment" or "loaded" ? LotState.Completed : LotState.Held, Assert.Single(mes.Lots).Status);
        if (id == "partial")
        {
            var job = Assert.Single(Assert.Single(Read<EapState>(session, EapModule.StateKey).Jobs).ProcessJobs);
            Assert.Single(job.Processed);
            Assert.Single(job.Interrupted!.Value);
        }
    }

    [Theory]
    [InlineData("dropCompletion", null)]
    [InlineData("dropResponse", "job.control.start")]
    [InlineData("delayResponse", "job.control.start")]
    [InlineData("duplicate", "job.control.start")]
    public void ArmedFaultRestoresOnceAndProductionSettlesOnce(string mode, string? service)
    {
        var scenario = LiveOperations.Prepare(Single);
        using var fixture = new IntegrationFixture();
        var path = fixture.At("full.jsonl");
        var checkpoint = fixture.At("checkpoint.json");
        var copy = fixture.At("resumed.jsonl");
        using (var session = ProductionSessions.Create(scenario, path))
        {
            session.RunUntil(default);
            Act(session, scenario, "link-fault", new { mode, service });
            session.Save(checkpoint);
            File.Copy(path, copy);
            session.Resume();
            Assert.Equal(LotState.Completed, Assert.Single(Read<MesState>(session, MesModule.StateKey).Lots).Status);
        }
        using (var resumed = ProductionSessions.RestoreInteractive(scenario, copy, checkpoint))
            resumed.Resume();
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(copy));
        var facts = JsonlJournal.Read(path).Entries.SelectMany(e => e.Record.Facts).ToArray();
        Assert.Single(facts, f => f.Type == EapModule.TriggeredFact);
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
        if (mode != "duplicate")
            Assert.Contains(facts, f => f.Type == "HostJobReconciliation" &&
                CanonicalJson.Deserialize<Reconciliation>(f.Payload).Decision == RecoveryDecision.Reconciled);
    }
}
