using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Material;

public sealed class MaterialLedgerTests
{
    private static readonly CarrierId Carrier = new("FOUP-001");
    private static readonly CarrierLocation OnLoadPort = new(CarrierLocationKind.LoadPort, "tool-a", 1);
    private static readonly WaferLocation Robot = new(WaferLocationKind.RobotEndEffector, "tool-a", "robot-a", 1);
    private static readonly WaferLocation Chamber = new(WaferLocationKind.ChamberSlot, "tool-a", "chamber-a", 1);

    [Theory]
    [InlineData(5)]
    [InlineData(12)]
    [InlineData(25)]
    public void Seed_PreservesExactLoadedSlotsAndWaferIdentities(int count)
    {
        var run = new MaterialRun();
        var slots = count switch
        {
            5 => new[] { 1, 4, 8, 16, 25 },
            12 => Enumerable.Range(1, 12).Select(index => index * 2 - 1).ToArray(),
            _ => Enumerable.Range(1, 25).ToArray(),
        };
        var wafers = slots.Select((slot, index) => Wafer(index + 1, InCarrier(slot))).ToArray();

        var seeded = run.Seed(SeedWith(wafers));

        Assert.Equal(CommitOutcome.Applied, seeded.Outcome);
        var state = run.Read();
        Assert.Single(state.Carriers);
        Assert.Equal(count, state.Wafers.Count());
        foreach (var wafer in wafers)
        {
            Assert.Equal(wafer, state.FindWafer(wafer.Id));
        }
        Assert.Equal(CanonicalJson.Hash(run.Checkpoint), CanonicalJson.Hash(run.Replay()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(26)]
    public void Seed_RejectsASlotOutsideItsCarrierCapacity(int invalidSlot)
    {
        var run = new MaterialRun();

        var seed = SeedWith(Wafer(1, InCarrier(1)), Wafer(2, InCarrier(invalidSlot)));
        AssertRejectedWithoutStateChange(run, () => run.Seed(seed));
        Assert.Null(run.Checkpoint.State.Get(MaterialModule.StateKey));
    }

    [Fact]
    public void Seed_RejectsDuplicateWaferIdentityAndTwoWafersInOnePosition()
    {
        var run = new MaterialRun();
        AssertRejectedWithoutStateChange(run, () => run.Seed(SeedWith(Wafer(1, InCarrier(1)), Wafer(1, InCarrier(2)))));
        AssertRejectedWithoutStateChange(run, () => run.Seed(SeedWith(Wafer(1, InCarrier(1)), Wafer(2, InCarrier(1)))));

        Assert.Equal(CommitOutcome.Applied, run.Seed(SeedWith(Wafer(1, InCarrier(1)))).Outcome);
        Assert.Single(run.Read().Wafers);
    }

    [Fact]
    public void Seed_RejectsUnknownCarriersAndUndeclaredEquipmentPositions()
    {
        var run = new MaterialRun();
        var missingCarrier = new WaferLocation(WaferLocationKind.CarrierSlot, "missing", "", 1);
        var undeclaredChamber = Chamber with { Position = "unknown-chamber" };

        AssertRejectedWithoutStateChange(run, () => run.Seed(SeedWith(Wafer(1, missingCarrier))));
        AssertRejectedWithoutStateChange(run, () => run.Seed(SeedWith(Wafer(1, undeclaredChamber))));
    }

    [Fact]
    public void Seed_RejectsDuplicateCarriersAndConflictingCarrierOccupancy()
    {
        var run = new MaterialRun();
        var seed = SeedWith(Wafer(1, InCarrier(1)));
        var secondPort = OnLoadPort with { Slot = 2 };
        AssertRejectedWithoutStateChange(run, () => run.Seed(seed with
        {
            Carriers = [.. seed.Carriers, new CarrierRecord(Carrier, 25, secondPort)],
            CarrierPositions = [OnLoadPort, secondPort],
        }));
        AssertRejectedWithoutStateChange(run, () => run.Seed(seed with
        {
            Carriers = [.. seed.Carriers, new CarrierRecord(new CarrierId("FOUP-002"), 25, OnLoadPort)],
        }));
    }

    [Fact]
    public void Seed_DoesNotReplaceTheExistingMaterialLedger()
    {
        var run = new MaterialRun();
        Assert.Equal(CommitOutcome.Applied, run.Seed(SeedWith(Wafer(1, InCarrier(1)))).Outcome);

        AssertRejectedWithoutStateChange(run, () => run.Seed(SeedWith(Wafer(2, InCarrier(2)))));

        Assert.NotNull(run.Read().FindWafer(Id(1)));
        Assert.Null(run.Read().FindWafer(Id(2)));
    }

    [Fact]
    public void Move_RejectsStaleVersionAndIncorrectSource()
    {
        var run = new MaterialRun();
        Assert.Equal(CommitOutcome.Applied, run.Seed(SeedWith(Wafer(1, InCarrier(1)))).Outcome);
        Assert.Equal(CommitOutcome.Applied,
            run.Move(new WaferMove(Id(1), InCarrier(1), Robot, ExpectedVersion: 0)).Outcome);
        Assert.Equal(new WaferRecord(Id(1), Robot, Version: 1), run.Read().FindWafer(Id(1)));

        AssertRejectedWithoutStateChange(run, () =>
            run.Move(new WaferMove(Id(1), Robot, Chamber, ExpectedVersion: 0)));
        AssertRejectedWithoutStateChange(run, () =>
            run.Move(new WaferMove(Id(1), InCarrier(1), Chamber, ExpectedVersion: 1)));
        AssertRejectedWithoutStateChange(run, () =>
            run.Move(new WaferMove(Id(2), Robot, Chamber)));

        Assert.Equal(CommitOutcome.Applied,
            run.Move(new WaferMove(Id(1), Robot, Chamber, ExpectedVersion: 1)).Outcome);
        Assert.Equal(new WaferRecord(Id(1), Chamber, Version: 2), run.Read().FindWafer(Id(1)));
    }

    [Fact]
    public void Move_BatchRejectsDuplicateWaferDestinationAndOccupiedStationarySlotAtomically()
    {
        var run = new MaterialRun();
        Assert.Equal(CommitOutcome.Applied, run.Seed(SeedWith(Wafer(1, InCarrier(1)), Wafer(2, InCarrier(3)))).Outcome);
        var notifications = new List<FactBatch>();
        using var subscription = run.Engine.Events.Subscribe(notifications.Add);

        AssertRejectedWithoutStateChange(run, () => run.Move(
            new WaferMove(Id(1), InCarrier(1), Robot),
            new WaferMove(Id(1), InCarrier(1), Chamber)));
        AssertRejectedWithoutStateChange(run, () => run.Move(
            new WaferMove(Id(1), InCarrier(1), Robot),
            new WaferMove(Id(2), InCarrier(3), Robot)));
        AssertRejectedWithoutStateChange(run, () =>
            run.Move(new WaferMove(Id(1), InCarrier(1), InCarrier(3))));
        AssertRejectedWithoutStateChange(run, () => run.Move(
            new WaferMove(Id(1), InCarrier(1), Robot),
            new WaferMove(Id(2), InCarrier(3), InCarrier(26))));

        Assert.Empty(notifications);
        Assert.Equal(new WaferRecord(Id(1), InCarrier(1)), run.Read().FindWafer(Id(1)));
        Assert.Equal(new WaferRecord(Id(2), InCarrier(3)), run.Read().FindWafer(Id(2)));
        Assert.Equal(CanonicalJson.Hash(run.Checkpoint), CanonicalJson.Hash(run.Replay()));
    }

    [Fact]
    public void Move_SimultaneousSwapAndSubsequentTransferPreserveEveryIdentityAcrossReplay()
    {
        var run = new MaterialRun();
        Assert.Equal(CommitOutcome.Applied, run.Seed(SeedWith(Wafer(1, InCarrier(1)), Wafer(2, InCarrier(3)))).Outcome);
        var notifications = new List<FactBatch>();
        using var subscription = run.Engine.Events.Subscribe(notifications.Add);

        var swap = run.Move(
            new WaferMove(Id(1), InCarrier(1), InCarrier(3), ExpectedVersion: 0),
            new WaferMove(Id(2), InCarrier(3), InCarrier(1), ExpectedVersion: 0));

        Assert.Equal(CommitOutcome.Applied, swap.Outcome);
        Assert.Single(notifications);
        var state = run.Read();
        Assert.Equal(new WaferRecord(Id(1), InCarrier(3), Version: 1), state.FindWafer(Id(1)));
        Assert.Equal(new WaferRecord(Id(2), InCarrier(1), Version: 1), state.FindWafer(Id(2)));
        Assert.Equal(2, state.Wafers.Count());
        Assert.Equal(CanonicalJson.Hash(run.Checkpoint.State), CanonicalJson.Hash(notifications[0].State));

        Assert.Equal(CommitOutcome.Applied, run.Move(
            new WaferMove(Id(1), InCarrier(3), Robot, ExpectedVersion: 1),
            new WaferMove(Id(2), InCarrier(1), Chamber, ExpectedVersion: 1)).Outcome);
        Assert.Equal(new WaferRecord(Id(1), Robot, Version: 2), run.Read().FindWafer(Id(1)));
        Assert.Equal(new WaferRecord(Id(2), Chamber, Version: 2), run.Read().FindWafer(Id(2)));
        Assert.Equal(CanonicalJson.Hash(run.Checkpoint), CanonicalJson.Hash(run.Replay()));
    }

    [Fact]
    public void ProductionHandlers_DoNotAllowUncoordinatedWaferMoves()
    {
        var material = new MaterialModule();

        Assert.Contains("material.seed", material.Handlers.Keys);
        Assert.DoesNotContain("material.move-wafers", material.Handlers.Keys);
    }

    [Fact]
    public void Transfer_ProtectsDestinationAndRequiresMatchingCompletion()
    {
        var run = new MaterialRun();
        Assert.Equal(CommitOutcome.Applied, run.Seed(SeedWith(Wafer(1, InCarrier(1)), Wafer(2, InCarrier(3)))).Outcome);
        var pickup = new WaferMove(Id(1), InCarrier(1), Robot, ExpectedVersion: 0);
        Assert.Equal(CommitOutcome.Applied, run.BeginTransfer(pickup, Chamber, "transfer-1").Outcome);
        Assert.Equal(new WaferReservation("transfer-1", Id(1), Chamber), Assert.Single(run.Read().WaferReservations));
        Assert.Equal(new WaferRecord(Id(1), Robot, Version: 1), run.Read().FindWafer(Id(1)));

        AssertRejectedWithoutStateChange(run, () => run.Move(new WaferMove(Id(2), InCarrier(3), Chamber)));
        AssertRejectedWithoutStateChange(run, () => run.Move(new WaferMove(Id(1), Robot, InCarrier(2))));
        var place = new WaferMove(Id(1), Robot, Chamber, ExpectedVersion: 1);
        AssertRejectedWithoutStateChange(run, () => run.CompleteTransfer(place, "wrong-id"));
        AssertRejectedWithoutStateChange(run, () => run.CompleteTransfer(place with { To = InCarrier(2) }, "transfer-1"));

        Assert.Equal(CommitOutcome.Applied, run.CompleteTransfer(place, "transfer-1").Outcome);
        Assert.Empty(run.Read().WaferReservations);
        Assert.Equal(new WaferRecord(Id(1), Chamber, Version: 2), run.Read().FindWafer(Id(1)));
        Assert.Equal(new WaferRecord(Id(2), InCarrier(3)), run.Read().FindWafer(Id(2)));
        Assert.Equal(CanonicalJson.Hash(run.Checkpoint), CanonicalJson.Hash(run.Replay()));
    }

    private static void AssertRejectedWithoutStateChange(MaterialRun run, Func<CommitRecord> submit)
    {
        var before = run.Checkpoint;

        var result = submit();

        Assert.Equal(CommitOutcome.Rejected, result.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Empty(result.Facts);
        Assert.Equal(before.StateVersion, run.Checkpoint.StateVersion);
        Assert.Equal(CanonicalJson.Hash(before.State), CanonicalJson.Hash(run.Checkpoint.State));
    }

    private static WaferId Id(int number) => new(FormattableString.Invariant($"wafer-{number:D2}"));

    private static WaferRecord Wafer(int number, WaferLocation location) => new(Id(number), location);

    private static WaferLocation InCarrier(int slot) => new(WaferLocationKind.CarrierSlot, Carrier.Value, "", slot);

    private static MaterialSeed SeedWith(params WaferRecord[] wafers) => new(
        [new CarrierRecord(Carrier, 25, OnLoadPort)], [.. wafers], [Robot, Chamber], [OnLoadPort]);

    private sealed class MaterialRun
    {
        private readonly MaterialModule _material = new();
        private readonly MemoryJournal _journal;
        private int _sequence;

        internal MaterialRun()
        {
            var manifest = new RunManifest(
                SimulationEngine.SchemaVersion, CanonicalJson.Hash("gate2-material"),
                CanonicalJson.Hash(SimulationState.Empty), SimulationEngine.KernelVersion,
                SimulationEngine.RandomAlgorithm, 42, SimulationEngine.TimeUnit, 20, 50);
            _journal = new MemoryJournal(manifest);
            var handlers = new Dictionary<string, ICommandHandler>(_material.Handlers, StringComparer.Ordinal);
            handlers.Add("material.move-wafers", new TestMoveHandler(_material));
            handlers.Add("test.begin-transfer", new TestTransferHandler(_material, begin: true));
            handlers.Add("test.complete-transfer", new TestTransferHandler(_material, begin: false));
            Engine = new SimulationEngine(manifest, _journal, handlers, _material);
        }

        internal SimulationEngine Engine { get; }
        internal SimulationCheckpoint Checkpoint => Engine.GetCheckpoint();

        internal MaterialState Read() => _material.Read(new CheckpointView(Checkpoint));
        internal SimulationCheckpoint Replay() => SimulationReplay.Restore(null, _journal.Records, _material);
        internal CommitRecord Seed(MaterialSeed seed) => Execute("material.seed", seed);
        internal CommitRecord Move(params WaferMove[] moves) => Execute("material.move-wafers", new MoveWafers([.. moves]));
        internal CommitRecord BeginTransfer(WaferMove move, WaferLocation destination, string reservationId) =>
            Execute("test.begin-transfer", new TransferRequest(move, reservationId, destination));
        internal CommitRecord CompleteTransfer(WaferMove move, string reservationId) =>
            Execute("test.complete-transfer", new TransferRequest(move, reservationId, null));

        private CommitRecord Execute<T>(string type, T payload)
        {
            var envelope = new CommandEnvelope(
                FormattableString.Invariant($"test:{++_sequence}"), type, 1, "material", "test",
                Engine.Now, EventPhase.Domain, CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(payload)));
            Engine.Submit(envelope);
            return Assert.IsType<CommitRecord>(Engine.RunNext());
        }
    }

    private sealed class TestMoveHandler(MaterialModule material) : ICommandHandler<MoveWafers>
    {
        public void Plan(MoveWafers command, IReadView view, ITransitionDraft draft)
        {
            if (material.MoveWafers(view, draft, command.Moves) is { } reason)
            {
                draft.Reject(reason);
            }
        }
    }

    private sealed record TransferRequest(WaferMove Move, string ReservationId, WaferLocation? Destination);

    private sealed class TestTransferHandler(MaterialModule material, bool begin) : ICommandHandler<TransferRequest>
    {
        public void Plan(TransferRequest command, IReadView view, ITransitionDraft draft)
        {
            var reason = begin
                ? material.BeginWaferTransfer(view, draft, command.Move, command.Destination!, command.ReservationId)
                : material.CompleteWaferTransfer(view, draft, command.Move, command.ReservationId);
            if (reason is not null)
            {
                draft.Reject(reason);
            }
        }
    }

    private sealed class CheckpointView(SimulationCheckpoint checkpoint) : IReadView
    {
        public SimTime Now => checkpoint.Now;
        public long StateVersion => checkpoint.StateVersion;
        public JsonElement? Get(string key) => checkpoint.State.Get(key);
    }

    private sealed class MemoryJournal(RunManifest manifest) : ICommitJournal
    {
        internal List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash(manifest));

        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            Position = new(record.CommitSequence, CanonicalJson.Hash(new { Position.Hash, Record = record }));
            return Position;
        }
    }
}
