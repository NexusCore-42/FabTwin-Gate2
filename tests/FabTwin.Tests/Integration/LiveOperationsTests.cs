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

public sealed class LiveOperationsTests
{
    private static Gate3bScenarioConfiguration Interior => Gate3bScenarioConfiguration.Load(
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3d_internal_transfer.yaml"));

    [Fact]
    public void SerialRouteUsesRealIntermediateSlotsAndReturnsEachWaferOnce()
    {
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(Interior, fixture.At("serial.jsonl"));
        var delivered = new List<string>();
        var phases = new List<int>();
        var samples = 0;
        while (session.Advance(new(1500), true) is { } record)
        {
            foreach (var fact in record.Facts)
            {
                if (fact.Type == EquipmentFacts.TransferProgress)
                {
                    var transfer = CanonicalJson.Deserialize<RobotChanged>(fact.Payload).Robot.Transfer!;
                    Assert.Equal(transfer.Due.Microseconds - session.QueryState().Now.Microseconds, transfer.Remaining.Microseconds);
                    Assert.Equal(transfer.Effector, Read<MaterialState>(session, MaterialModule.StateKey).FindWafer(transfer.Wafer)!.Location);
                    samples++;
                }
                if (fact.Type == EquipmentFacts.WaferTransferCompleted)
                {
                    var t = CanonicalJson.Deserialize<RobotChanged>(fact.Payload).CompletedTransfer!;
                    var material = Read<MaterialState>(session, MaterialModule.StateKey);
                    Assert.Equal(t.Destination, material.FindWafer(t.Wafer)!.Location);
                    Assert.Empty(material.WaferReservations);
                    delivered.Add(t.Wafer.Value + "/" + t.Destination.Kind);
                }
                if (fact.Type is EquipmentFacts.ProcessingStarted or EquipmentFacts.ProcessingPhaseCompleted)
                    phases.Add(Read<EquipmentState>(session, "equipment/etch-a").Chambers.Single().Work!.PhaseIndex);
            }
        }
        Assert.Equal(12 * 19, samples);
        Assert.Equal(new[] {0,1,2,0,1,2}, phases);
        Assert.Equal(new[] {"wafer-a","wafer-a-second"}.SelectMany(w =>
            new[] {"BufferSlot","LoadLockSlot","ChamberSlot","LoadLockSlot","BufferSlot","CarrierSlot"}.Select(k => w+"/"+k)), delivered);
        Assert.Equal(LotState.Completed, Read<MesState>(session, MesModule.StateKey).Lots.Single().Status);
    }

    [Theory]
    [InlineData(42, "RobotEndEffector")]
    [InlineData(56, "BufferSlot")]
    [InlineData(85, "LoadLockSlot")]
    [InlineData(54, "BufferSlot")]
    [InlineData(120, "ChamberSlot")]
    [InlineData(130, "ChamberSlot")]
    [InlineData(165, "ChamberSlot")]
    [InlineData(230, "BufferSlot")]
    [InlineData(240, "RobotEndEffector")]
    [InlineData(196, "LoadLockSlot")]
    public void InternalFaultFreezesCustodyAndRestoresExactly(long at, string kind)
    {
        var config = Interior;
        using var fixture = new IntegrationFixture();
        var path = fixture.At("continuous.jsonl");
        var checkpoint = fixture.At("paused.json");
        var fork = fixture.At("fork.jsonl");
        void Finish(IProductionSession session)
        {
            session.RunThroughTime(new(at+40));
            Assert.Equal(kind, Read<MaterialState>(session, MaterialModule.StateKey).FindWafer(new("wafer-a"))!.Location.Kind.ToString());
            Act(session, config, "equipment-recover", new {equipmentId="etch-a"});
            session.Resume();
            Assert.Equal(LotState.Completed, Read<MesState>(session, MesModule.StateKey).Lots.Single().Status);
        }
        using (var session = ProductionSessions.Create(config, path))
        {
            session.RunThroughTime(new(at));
            Act(session, config, "equipment-fault", new {equipmentId="etch-a"});
            session.Save(checkpoint);
            File.Copy(path, fork);
            Finish(session);
        }
        using (var resumed = ProductionSessions.RestoreInteractive(config, fork, checkpoint)) Finish(resumed);
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(fork));
    }
    [Theory]
    [InlineData(42)]
    [InlineData(85)]
    [InlineData(130)]
    public void LocalModeAndChamberInterlockOutliveEquipmentRecovery(long at)
    {
        var config = Interior;
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(config, fixture.At("overlap.jsonl"));
        session.RunThroughTime(new(at));
        var tool = new { equipmentId = "etch-a" };
        var chamber = new { equipmentId = "etch-a", chamberId = "ch-a" };
        var ledger = CanonicalJson.Hash(Read<MaterialState>(session, MaterialModule.StateKey));
        Act(session, config, "equipment-fault", tool);
        Act(session, config, "chamber-fault", chamber);
        Act(session, config, "equipment-local", tool);
        Act(session, config, "equipment-recover", tool);
        session.RunThroughTime(new(at + 40));
        Assert.Equal(ledger, CanonicalJson.Hash(Read<MaterialState>(session, MaterialModule.StateKey)));
        Act(session, config, "chamber-recover", chamber);
        session.RunThroughTime(new(at + 60));
        Assert.Equal(ledger, CanonicalJson.Hash(Read<MaterialState>(session, MaterialModule.StateKey)));
        Act(session, config, "equipment-remote", tool);
        session.Resume();
        var mes = Read<MesState>(session, MesModule.StateKey);
        Assert.Equal(LotState.Completed, mes.Lots.Single().Status);
        Assert.Equal(2, mes.Visits.Single().Completion!.ProcessingRuns.Length);
    }

    [Theory]
    [InlineData(42)]
    [InlineData(130)]
    [InlineData(260)]
    public void AbortCannotSettleOrDisposeInFlightMaterial(long at)
    {
        var config = Interior;
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(config, fixture.At("abort.jsonl"));
        session.RunThroughTime(new(at));
        var job = Read<EquipmentJobs>(session, "device-jobs/etch-a").Active!;
        var before = Read<MaterialState>(session, MaterialModule.StateKey);
        Act(session, config, "abort-job", new { equipmentId = "etch-a", controlJobId = job.ControlId });
        session.Resume();
        var mes = Read<MesState>(session, MesModule.StateKey);
        Assert.Null(mes.Visits.Single().Completion);
        Assert.NotEqual(LotState.Completed, mes.Lots.Single().Status);
        var after = Read<MaterialState>(session, MaterialModule.StateKey);
        Assert.Equal(CanonicalJson.Hash(before.Wafers), CanonicalJson.Hash(after.Wafers));
        if (at == 130) return;
        var flight = Read<EquipmentState>(session, "equipment/etch-a").Robots.Single().Transfer!;
        Assert.True(flight.EngineeringHold && flight.IsPaused);
        Assert.Equal(flight.ReservationId, Assert.Single(after.WaferReservations).Id);
    }

    [Fact]
    public void RehydratedHostReportPreservesAuthorityButForgedMaterialIsDetected()
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.At("host-boundary.jsonl");
        long commit;
        using (var session = ProductionSessions.Create(Interior, path))
        {
            session.RunThroughTime(new(60));
            commit = session.QueryState().CommitSequence;
        }
        var audit = new Gate3bAudit();
        var negative = new Gate3bAudit();
        var injected = false;
        ProductionSessions.Inspect(path, commit, (record, state) =>
        {
            var independent = CanonicalJson.Deserialize<SimulationState>(
                JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(state)));
            audit.Observe(record, independent);
            if (!injected && record.Facts.Any(f => f.Type == "HostReportReceived") &&
                record.Facts.All(f => f.Module == "eap") && record.Now.Microseconds > 34)
            {
                var ledger = CanonicalJson.Deserialize<MaterialState>(state.Get(MaterialModule.StateKey)!.Value);
                var wafer = ledger.Wafers.First();
                var forged = ledger with { Wafers = ledger.Wafers.SetItem(0, wafer with { Location = ledger.Wafers.Last().Location }) };
                var altered = JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(forged));
                negative.Observe(record, new SimulationState(state.Values.SetItem(MaterialModule.StateKey, altered)));
                injected = true;
            }
            else if (!injected) negative.Observe(record, state);
        });
        Assert.True(injected);
        Assert.True(audit.Passed);
        Assert.False(negative.Passed);
    }

    private sealed class EvidenceView(SimulationCheckpoint snapshot, MaterialState material) : IReadView
    {
        public SimTime Now => snapshot.Now;
        public long StateVersion => snapshot.StateVersion;
        public JsonElement? Get(string key) => key == MaterialModule.StateKey
            ? JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(material)) : snapshot.State.Get(key);
    }

    private sealed class RecoveryProposal : ITransitionDraft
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

    [Theory]
    [InlineData("valid")]
    [InlineData("lost-lease")]
    [InlineData("departed-carrier")]
    [InlineData("wrong-wafer-version")]
    [InlineData("wrong-owner")]
    [InlineData("missing-wafer")]
    [InlineData("wrong-effector")]
    [InlineData("missing-carrier")]
    public void RecoveryRequiresPhysicalEvidence(string evidence)
    {
        using var fixture = new IntegrationFixture();
        var config = Interior;
        using var session = ProductionSessions.Create(config, fixture.At("evidence.jsonl"));
        session.RunThroughTime(new(1));
        var initial = Read<MaterialState>(session, MaterialModule.StateKey);
        session.RunThroughTime(new(42));
        var tool = new { equipmentId = "etch-a" };
        Act(session, config, "equipment-fault", tool);
        var current = Read<MaterialState>(session, MaterialModule.StateKey);
        var wafer = current.FindWafer(new("wafer-a"))!;
        // Only the isolated planning view receives conflicting evidence. Never change the journal or live state.
        var observed = evidence switch
        {
            "missing-carrier" => current with { Carriers = [] },
            "wrong-owner" => current with { WaferReservations = [current.WaferReservations.Single() with { Wafer = new("other") }] },
            "missing-wafer" => current with { Wafers = current.Wafers.Remove(wafer) },
            "wrong-effector" => current with { Wafers = current.Wafers.Replace(wafer, wafer with { Location = wafer.Location with { Slot = 2 } }) },
            "lost-lease" => current with { WaferReservations = [] },
            "departed-carrier" => current with { Carriers = initial.Carriers },
            "wrong-wafer-version" => current with { Wafers = current.Wafers.Replace(wafer, wafer with { Version = wafer.Version + 1 }) },
            _ => current
        };
        var proposal = new RecoveryProposal();
        var command = Build(session, config, "equipment-recover", tool);
        var handler = new EquipmentModule(new MaterialModule(), null, null, productionMode: true).Handlers[EquipmentCommands.Recover];
        handler.Plan(command, new EvidenceView(session.QueryState(), observed), proposal);
        if (evidence != "valid")
        {
            Assert.Contains("Engineering review", proposal.Rejection);
            Assert.Empty(proposal.Facts);
            Assert.Empty(proposal.Scheduled);
        }
        Assert.Equal(evidence == "valid", proposal.Facts.Any(f => f.Type == EquipmentFacts.WaferTransferResumed));
        Assert.Equal(evidence == "valid", proposal.Scheduled.Any(c => c.Type == EquipmentCommands.CompleteTransfer));
        Assert.Equal(CanonicalJson.Hash(current), CanonicalJson.Hash(Read<MaterialState>(session, MaterialModule.StateKey)));
    }

    [Fact]
    public void OnlineRecoveryCannotBypassTheDomainByOmittingOrChangingDecision()
    {
        using var fixture = new IntegrationFixture();
        var config = Interior;
        using var session = ProductionSessions.Create(config, fixture.At("identity.jsonl"));
        session.RunThroughTime(new(85));
        var tool = new { equipmentId = "etch-a" };
        Act(session, config, "equipment-fault", tool);
        var valid = Build(session, config, "equipment-recover", tool);
        var fault = CanonicalJson.Deserialize<SetFault>(valid.Payload);
        var snapshot = session.QueryState();
        foreach (var decision in new FaultDecision?[] { null, fault.Decision! with { Confirmed = false },
            fault.Decision! with { Version = 0 }, fault.Decision! with { Id = "retired" } })
        {
            var input = valid with { CommandId = $"invalid/{session.QueryState().CommitSequence}",
                Payload = JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(fault with { Decision = decision })) };
            session.Submit(input);
            var rejected = session.RunNext()!;
            Assert.Equal(CommitOutcome.Rejected, rejected.Outcome);
            Assert.Empty(rejected.Facts);
            Assert.Equal(CanonicalJson.Hash(snapshot.State), CanonicalJson.Hash(session.QueryState().State));
            Assert.Equal(CanonicalJson.Hash(snapshot.Pending), CanonicalJson.Hash(session.QueryState().Pending));
        }
    }

    private static Gate3bScenarioConfiguration Single => Gate3bScenarioConfiguration.Load(
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3b_single_lot.yaml"));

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
