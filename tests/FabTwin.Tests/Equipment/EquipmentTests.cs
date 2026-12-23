using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Equipment;

public sealed class EquipmentTests
{
    private static readonly EquipmentId Tool = new("test-tool");
    private static readonly ChamberId Slow = new("slow");
    private static readonly ChamberId Fast = new("fast");
    private static readonly LoadPortId Port = new("test-port");
    private static readonly RobotId Robot = new("transfer-arm");
    private static readonly CarrierId Carrier = new("carrier");
    private static readonly WaferId First = new("first-wafer");
    private static readonly WaferId Second = new("second-wafer");
    private const string Recipe = "etch-alpha";

    [Fact]
    public void RobotReservesDestinationAndConflictingRequestCannotMoveAnotherWafer()
    {
        var run = new Fixture(new(First, CarrierSlot(1)), new(Second, CarrierSlot(5)));
        Assert.Equal(CarrierPresence.Detected, run.PortStatus.Presence);
        Assert.Equal(Carrier, run.PortStatus.Occupant);
        run.Send("move-first", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(1), ChamberSlot(Slow)), 1);
        run.Send("competing", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 2, Second, CarrierSlot(5), ChamberSlot(Fast)), 1);

        run.Engine.RunUntil(new(1));

        Assert.Equal(CommitOutcome.Rejected, run.Commit("competing").Outcome);
        Assert.Empty(run.Commit("competing").Facts);
        Assert.Equal(Effector(1), run.Material.FindWafer(First)!.Location);
        Assert.Equal(CarrierSlot(5), run.Material.FindWafer(Second)!.Location);
        Assert.Equal(ChamberSlot(Slow), Assert.Single(run.Material.WaferReservations).Destination);
        Assert.Contains(run.Commit("move-first").Facts, fact => fact.Type == EquipmentFacts.WaferTransferStarted);
        Assert.Contains(run.Commit("move-first").Facts, fact => fact.Module == "material");

        run.Engine.RunUntil(new(6));

        Assert.Empty(run.Material.WaferReservations);
        Assert.Equal(ChamberSlot(Slow), run.Material.FindWafer(First)!.Location);
        Assert.Null(Assert.Single(run.State.Robots).Transfer);
        run.AssertReplay();
    }

    [Fact]
    public void SetupCannotInterruptAnAlreadyReservedInboundWafer()
    {
        var run = new Fixture(new WaferRecord(First, CarrierSlot(1)));
        run.Send("move", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(1), ChamberSlot(Slow)), 1);
        run.Send("competing-setup", EquipmentCommands.Setup, new SetupChamber(Tool, Slow, Recipe), 3);
        run.Send("subsequent-setup", EquipmentCommands.Setup, new SetupChamber(Tool, Slow, Recipe), 7);
        run.Engine.RunUntil(new(12));
        Assert.Equal(CommitOutcome.Rejected, run.Commit("competing-setup").Outcome);
        Assert.Equal(CommitOutcome.Applied, run.Commit("subsequent-setup").Outcome);
        Assert.Equal(ChamberSlot(Slow), run.Material.FindWafer(First)!.Location);
        Assert.Empty(run.Material.WaferReservations);
        run.AssertReplay();
    }

    [Fact]
    public void TransferChecksSourceEquipmentCapacityOccupancyAndVersion()
    {
        var run = new Fixture(new(First, CarrierSlot(1)), new(Second, ChamberSlot(Slow)));
        run.Send("wrong-source", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(2), ChamberSlot(Fast)), 1);
        run.Send("occupied", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(1), ChamberSlot(Slow)), 2);
        run.Send("bad-slot", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(1), ChamberSlot(Slow, 2)), 3);
        run.Send("other-tool", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(1), ChamberSlot(Fast) with { Owner = "other-tool" }), 4);
        run.Send("stale-version", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(1), ChamberSlot(Fast)), 5, expectedVersion: 1);

        run.Engine.RunUntil(new(10));

        foreach (string command in new[] { "wrong-source", "occupied", "bad-slot", "other-tool", "stale-version" })
        {
            Assert.Equal(CommitOutcome.Rejected, run.Commit(command).Outcome);
            Assert.Empty(run.Commit(command).Facts);
        }
        Assert.Equal(CarrierSlot(1), run.Material.FindWafer(First)!.Location);
        Assert.Equal(ChamberSlot(Slow), run.Material.FindWafer(Second)!.Location);
        Assert.Empty(run.Material.WaferReservations);
        run.AssertReplay();
    }

    [Fact]
    public void EquipmentFaultWhileTransferringPreservesLocationAndResumesUsingNewVersion()
    {
        var run = new Fixture(new WaferRecord(First, CarrierSlot(1)));
        run.Send("move", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(1), ChamberSlot(Slow)), 1);
        run.Send("interrupt", EquipmentCommands.Fault, new SetFault(Tool, null, "robot-interlock"),
            3, EventPhase.Availability);
        run.Send("restore", EquipmentCommands.Recover, new SetFault(Tool, null, "robot-interlock"),
            10, EventPhase.Availability);

        run.Engine.RunUntil(new(6));
        Assert.Equal(EquipmentHealth.Down, run.State.Health);
        Assert.Equal(Effector(1), run.Material.FindWafer(First)!.Location);
        Assert.True(Assert.Single(run.State.Robots).Transfer!.IsPaused);
        Assert.Single(run.Material.WaferReservations);
        Assert.Contains(run.Journal.Records,
            row => row.Trigger?.Command.Type == EquipmentCommands.CompleteTransfer && row.Outcome == CommitOutcome.Rejected);

        run.Engine.RunUntil(new(12));
        Assert.Equal(Effector(1), run.Material.FindWafer(First)!.Location);
        run.Engine.RunUntil(new(13));
        Assert.Equal(ChamberSlot(Slow), run.Material.FindWafer(First)!.Location);
        Assert.Empty(run.Material.WaferReservations);
        Assert.Null(Assert.Single(run.State.Robots).Transfer);
        run.AssertReplay();
    }

    [Fact]
    public void ChamberFaultPausesItsOwnWorkAndIgnoresOldCompletionWhileOtherChamberRuns()
    {
        var run = new Fixture(new(First, ChamberSlot(Slow)), new(Second, ChamberSlot(Fast)));
        run.Send("setup-slow", EquipmentCommands.Setup, new SetupChamber(Tool, Slow, Recipe), 1);
        run.Send("setup-fast", EquipmentCommands.Setup, new SetupChamber(Tool, Fast, Recipe), 1);
        run.Send("slow-start", EquipmentCommands.Start, new StartProcessing(Tool, Slow, Recipe, [First]), 4);
        run.Send("fast-start", EquipmentCommands.Start, new StartProcessing(Tool, Fast, Recipe, [Second]), 4);
        run.Send("fault-a", EquipmentCommands.Fault, new SetFault(Tool, Slow, "sensor-a"), 7, EventPhase.Availability);
        run.Send("fault-b", EquipmentCommands.Fault, new SetFault(Tool, Slow, "sensor-b"), 8, EventPhase.Availability);
        run.Send("recover-a", EquipmentCommands.Recover, new SetFault(Tool, Slow, "sensor-a"), 25, EventPhase.Availability);
        run.Send("recover-b", EquipmentCommands.Recover, new SetFault(Tool, Slow, "sensor-b"), 30, EventPhase.Availability);

        run.Engine.RunUntil(new(25));

        Assert.Equal(EquipmentHealth.Degraded, run.State.Health);
        Assert.Equal(ChamberProcessing.Paused, run.Chamber(Slow).Processing);
        Assert.Equal(ChamberSetup.Ready, run.Chamber(Slow).Setup);
        Assert.Equal(ChamberFault.Active, run.Chamber(Slow).Fault);
        Assert.Equal(17, run.Chamber(Slow).Work!.Remaining.Microseconds);
        Assert.Equal(ChamberProcessing.Idle, run.Chamber(Fast).Processing);
        Assert.Contains(run.Journal.Records, row => row.Now == new SimTime(10) &&
            row.Facts.Any(fact => fact.Type == EquipmentFacts.ProcessingCompleted));
        Assert.Contains(run.Journal.Records, row => row.Now == new SimTime(24) &&
            row.Trigger?.Command.Type == EquipmentCommands.Finish && row.Outcome == CommitOutcome.Rejected);
        Assert.Equal(ChamberSlot(Slow), run.Material.FindWafer(First)!.Location);

        run.Engine.RunUntil(new(46));
        Assert.Equal(EquipmentHealth.Up, run.State.Health);
        Assert.Equal(ChamberProcessing.Processing, run.Chamber(Slow).Processing);
        run.Engine.RunUntil(new(47));
        Assert.Equal(ChamberProcessing.Idle, run.Chamber(Slow).Processing);
        Assert.Equal(ChamberSlot(Slow), run.Material.FindWafer(First)!.Location);
        var completions = run.Journal.Records.SelectMany(row => row.Facts)
            .Where(fact => fact.Type == EquipmentFacts.ProcessingCompleted).ToArray();
        Assert.Equal(2, completions.Length);
        var completed = CanonicalJson.Deserialize<ChamberChanged>(completions[1].Payload).CompletedWork!;
        Assert.Equal(First, Assert.Single(completed.Wafers));
        Assert.Equal(3, completed.Version);
        run.AssertReplay();
    }

    [Fact]
    public void RecipeSetupAndProcessingValidateCapabilityAndChamberCapacity()
    {
        var run = new Fixture(new(First, ChamberSlot(Slow)), new(Second, ChamberSlot(Fast)));
        run.Send("bad-recipe", EquipmentCommands.Setup, new SetupChamber(Tool, Slow, "unknown"), 1);
        run.Send("unconfigured", EquipmentCommands.Start, new StartProcessing(Tool, Slow, Recipe, [First]), 2);
        run.Send("setup", EquipmentCommands.Setup, new SetupChamber(Tool, Slow, Recipe), 3);
        run.Send("too-many", EquipmentCommands.Start, new StartProcessing(Tool, Slow, Recipe, [First, Second]), 6);
        run.Send("wrong-wafer-location", EquipmentCommands.Start, new StartProcessing(Tool, Slow, Recipe, [Second]), 7);
        run.Send("correct-start", EquipmentCommands.Start, new StartProcessing(Tool, Slow, Recipe, [First]), 8);

        run.Engine.RunUntil(new(8));

        foreach (string command in new[] { "bad-recipe", "unconfigured", "too-many", "wrong-wafer-location" })
            Assert.Equal(CommitOutcome.Rejected, run.Commit(command).Outcome);
        Assert.Equal(EquipmentProcessing.Processing, run.State.Processing);
        Assert.Equal(28, run.Chamber(Slow).Work!.Due.Microseconds);
        Assert.Contains(run.Journal.Records, row => row.Now == new SimTime(5) &&
            row.Facts.Any(fact => fact.Type == EquipmentFacts.SetupCompleted));
        run.AssertReplay();
    }

    [Fact]
    public void IndependentControlAndMaintenanceStatesDoNotRedefinePhysicalHealth()
    {
        var run = new Fixture(new WaferRecord(First, ChamberSlot(Slow)));
        run.Send("local", EquipmentCommands.ChangeControl, new SetEquipmentControl(Tool, EquipmentControl.Local), 1);
        run.Send("local-setup", EquipmentCommands.Setup, new SetupChamber(Tool, Slow, Recipe), 2);
        run.Send("maintenance", EquipmentCommands.ChangeMaintenance,
            new SetEquipmentMaintenance(Tool, EquipmentMaintenance.Active), 3);

        run.Engine.RunUntil(new(3));

        Assert.Equal(CommitOutcome.Rejected, run.Commit("local-setup").Outcome);
        Assert.Equal(EquipmentControl.Local, run.State.Control);
        Assert.Equal(EquipmentMaintenance.Active, run.State.Maintenance);
        Assert.Equal(EquipmentHealth.Up, run.State.Health);
        Assert.Equal(EquipmentProcessing.Idle, run.State.Processing);
        Assert.Equal(ChamberAvailability.Enabled, run.Chamber(Slow).Availability);
        Assert.Equal(ChamberFault.Clear, run.Chamber(Slow).Fault);
        Assert.Equal(PortAccessMode.Automatic, run.PortStatus.Port.AccessMode);
        run.AssertReplay();
    }

    [Fact]
    public void EquipmentDefinitionRejectsDuplicateModuleIdsAndUnqualifiedChamberRecipes()
    {
        var definition = Config();
        Assert.Null(EquipmentModule.Validate(definition));
        Assert.NotNull(EquipmentModule.Validate(definition with { RecipeIds = ["different"] }));
        Assert.NotNull(EquipmentModule.Validate(definition with
        {
            Modules = [new PositionModuleDefinition(Robot.Value, WaferLocationKind.BufferSlot, 1)]
        }));
    }

    [Fact]
    public void CompetingPickAndInvalidReleaseCannotStealPausedTransfer()
    {
        var run = new Fixture(new WaferRecord(First, CarrierSlot(5)), new WaferRecord(Second, CarrierSlot(6)));
        run.Send("owner", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 1, First, CarrierSlot(5), ChamberSlot(Slow)), 1);
        run.Send("competing-pick", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 2, First, CarrierSlot(5), ChamberSlot(Fast)), 2);
        run.Send("fault", EquipmentCommands.Fault, new SetFault(Tool, null, "jam"), 3);
        run.Engine.RunUntil(new(3));
        var custody = run.Material;
        var flight = Assert.Single(run.State.Robots).Transfer!;
        Assert.True(flight.IsPaused);
        Assert.Equal(Effector(1), Assert.Single(custody.Wafers, w => w.Id == First).Location);
        Assert.Equal(flight.ReservationId, Assert.Single(custody.WaferReservations).Id);
        run.Send("steal", EquipmentCommands.BeginTransfer,
            new TransferWafer(Tool, Robot, 2, Second, CarrierSlot(6), ChamberSlot(Slow)), 4);
        run.Send("forged-release", EquipmentCommands.CompleteTransfer,
            new FinishWaferTransfer(Tool, Robot, flight.OperationId, flight.Version), 5);
        run.Engine.RunUntil(new(8));
        foreach (var id in new[] { "competing-pick", "steal", "forged-release" })
        {
            Assert.Equal(CommitOutcome.Rejected, run.Commit(id).Outcome);
            Assert.Empty(run.Commit(id).Facts);
        }
        Assert.Equal(CanonicalJson.Hash(custody), CanonicalJson.Hash(run.Material));
        Assert.Equal(flight, Assert.Single(run.State.Robots).Transfer);
        run.Send("resume", EquipmentCommands.Recover, new SetFault(Tool, null, "jam"), 9);
        run.Engine.RunUntil(new(15));
        Assert.Equal(ChamberSlot(Slow), run.Material.FindWafer(First)!.Location);
        Assert.Empty(run.Material.WaferReservations);
        Assert.Single(run.Journal.Records.SelectMany(r=>r.Facts), f=>f.Type==EquipmentFacts.WaferTransferCompleted);
        run.AssertReplay();
    }

    private static WaferLocation CarrierSlot(int slot) => new(WaferLocationKind.CarrierSlot, Carrier.Value, "", slot);
    private static WaferLocation ChamberSlot(ChamberId chamber, int slot = 1) =>
        new(WaferLocationKind.ChamberSlot, Tool.Value, chamber.Value, slot);
    private static WaferLocation Effector(int slot) => new(WaferLocationKind.RobotEndEffector, Tool.Value, Robot.Value, slot);

    private static EquipmentDefinition Config() => new(Tool,
        [new ChamberDefinition(Slow, 1, [new RecipeCapability(Recipe, new(2), new(20))]),
         new ChamberDefinition(Fast, 1, [new RecipeCapability(Recipe, new(1), new(6))])],
        [new LoadPortDefinition(Port)], [new RobotDefinition(Robot, 2, new(5))],
        [new PositionModuleDefinition("buffer", WaferLocationKind.BufferSlot, 2),
         new PositionModuleDefinition("load-lock", WaferLocationKind.LoadLockSlot, 2),
         new PositionModuleDefinition("transfer", WaferLocationKind.TransferModuleSlot, 1),
         new PositionModuleDefinition("measurement", WaferLocationKind.MetrologyStage, 1),
         new PositionModuleDefinition("quarantine", WaferLocationKind.Quarantine, 2)],
        [Recipe]);

    private sealed class Fixture
    {
        private readonly MaterialModule _material = new();
        private readonly EquipmentModule _equipment;
        private readonly Reducer _reducer = new();
        public SimulationEngine Engine { get; }
        public JournalMemory Journal { get; }
        private IReadView View => new CheckpointView(Engine.GetCheckpoint());
        public MaterialState Material => _material.Read(View);
        public EquipmentState State => EquipmentModule.Read(View, Tool)!;
        public LoadPortObservation PortStatus => _equipment.ReadLoadPort(View, Tool, Port)!;

        public Fixture(params WaferRecord[] wafers)
        {
            _equipment = new EquipmentModule(_material);
            var manifest = new RunManifest(SimulationEngine.SchemaVersion, CanonicalJson.Hash("equipment-tests"),
                CanonicalJson.Hash(SimulationState.Empty), SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm,
                1, SimulationEngine.TimeUnit, 100, 20);
            Journal = new JournalMemory(manifest);
            var handlers = _equipment.Handlers.Concat(_material.Handlers).ToDictionary();
            Engine = new SimulationEngine(manifest, Journal, handlers, _reducer);
            var loadPort = new CarrierLocation(CarrierLocationKind.LoadPort, Port.Value, 1);
            var definition = Config();
            var positions = definition.Modules.SelectMany(module => Enumerable.Range(1, module.Capacity)
                .Select(slot => new WaferLocation(module.Kind, Tool.Value, module.Id, slot)));
            Send("configure", EquipmentCommands.Configure, definition, 0);
            Send("material", "material.seed",
                new MaterialSeed([new CarrierRecord(Carrier, 25, loadPort)], [.. wafers],
                    [ChamberSlot(Slow), ChamberSlot(Fast), Effector(1), Effector(2), .. positions], [loadPort]), 0);
            Engine.RunUntil(default);
            Assert.Equal(CommitOutcome.Applied, Commit("configure").Outcome);
            Assert.Equal(CommitOutcome.Applied, Commit("material").Outcome);
        }

        public void Send<T>(string id, string type, T payload, long time, EventPhase phase = EventPhase.Domain,
            long? expectedVersion = null)
        {
            using var document = JsonDocument.Parse(CanonicalJson.Serialize(payload));
            Engine.Submit(new CommandEnvelope(id, type, 1, Tool.Value, "equipment-tests", new(time), phase,
                document.RootElement, ExpectedVersion: expectedVersion));
        }

        public ChamberState Chamber(ChamberId id) => State.Chambers.Single(chamber => chamber.Definition.Id == id);
        public CommitRecord Commit(string id) => Journal.Records.Single(row => row.Trigger?.Command.CommandId == id);
        public void AssertReplay() => Assert.Equal(CanonicalJson.Hash(Engine.GetCheckpoint()),
            CanonicalJson.Hash(SimulationReplay.Restore(null, Journal.Records, _reducer)));
    }

    private sealed class Reducer : IStateReducer
    {
        private readonly EquipmentReducer _equipment = new();
        private readonly MaterialModule _material = new();
        public SimulationState Apply(Fact fact, SimulationState state) =>
            _equipment.Apply(fact, _material.Apply(fact, state));
    }

    private sealed record CheckpointView(SimulationCheckpoint Checkpoint) : IReadView
    {
        public SimTime Now => Checkpoint.Now;
        public long StateVersion => Checkpoint.StateVersion;
        public JsonElement? Get(string key) => Checkpoint.State.Get(key);
    }

    private sealed class JournalMemory(RunManifest manifest) : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash(manifest));
        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            Position = new(record.CommitSequence, CanonicalJson.Hash(new { Position.Hash, Record = record }));
            return Position;
        }
    }
}
