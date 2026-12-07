using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Amhs;

public sealed class CarrierHandoffTests
{
    private static readonly EquipmentId Tool = new("tool");
    private static readonly LoadPortId PortId = new("port");
    private static readonly CarrierLocation Stock = new(CarrierLocationKind.StockerSlot, "s", 1);
    private static readonly CarrierLocation OtherStock = new(CarrierLocationKind.StockerSlot, "s", 2);
    private static readonly CarrierLocation Port = new(CarrierLocationKind.LoadPort, "port", 1);
    private static readonly CarrierLocation Vehicle = new(CarrierLocationKind.Oht, "o", 1);
    private static readonly CarrierId Carrier = new("first");

    [Fact]
    public void StockerToPortAndBackKeepsTheWaferInItsCarrierSlot()
    {
        var test = new Fixture();
        test.Request("in", Carrier, Stock, Port, 0, 30);
        test.Request("out", Carrier, Port, Stock, 31, 50);
        test.Engine.RunUntil(new(100));
        Assert.Equal(Stock, test.Ledger.FindCarrier(Carrier)!.Location);
        Assert.Equal(new WaferLocation(WaferLocationKind.CarrierSlot, Carrier.Value, "", 3), test.Ledger.Wafers[0].Location);
        Assert.All(test.State.Executions, work => Assert.Equal(TransferPhase.Completed, work.Phase));
        Assert.Null(test.Equipment.LoadPorts[0].ReservationId);
        Assert.Empty(test.Ledger.CarrierReservations);
        Assert.Equal(4, test.Records.SelectMany(record => record.Facts).Count(f => f.Type == MaterialModule.CarrierMovedFact));
        Assert.Equal(CanonicalJson.Hash(test.Engine.GetCheckpoint()), CanonicalJson.Hash(test.Replay()));
    }

    [Theory]
    [InlineData(1, TransferPhase.PickingUp, CarrierLocationKind.StockerSlot)]
    [InlineData(6, TransferPhase.Traveling, CarrierLocationKind.Oht)]
    [InlineData(16, TransferPhase.Docked, CarrierLocationKind.LoadPort)]
    public void TimeoutPreservesCustodyAndRequiresMatchingPhysicalRecovery(int deadline, TransferPhase phase,
        CarrierLocationKind expectedLocation)
    {
        var test = new Fixture();
        test.Request("in", Carrier, Stock, Port, 0, deadline);
        test.Request("second", new CarrierId("other"), OtherStock, Port, 21, 50);
        test.Engine.RunUntil(new(25));

        var blocked = Assert.Single(test.State.Executions);
        Assert.Equal(TransferPhase.RecoveryRequired, blocked.Phase);
        Assert.Equal(phase, blocked.FailedPhase);
        var actual = test.Ledger.FindCarrier(Carrier)!.Location;
        Assert.Equal(expectedLocation, actual.Kind);
        Assert.Equal(PortRecovery.Required, test.Equipment.LoadPorts[0].Recovery);
        Assert.Single(test.Ledger.CarrierReservations);
        Assert.Equal(CommitOutcome.Rejected, test.Records.Single(r => r.Trigger?.Command.CommandId == "second").Outcome);

        var wrong = actual == Stock ? Port : Stock;
        test.Submit("wrong", AmhsCommands.Recover, new RecoverTransport("in", wrong, new(40)), 26);
        test.Submit("recover", AmhsCommands.Recover, new RecoverTransport("in", actual, new(40)), 27);
        test.Engine.RunUntil(new(100));

        Assert.Equal(CommitOutcome.Rejected, test.Records.Single(r => r.Trigger?.Command.CommandId == "wrong").Outcome);
        Assert.Equal(TransferPhase.Completed, Assert.Single(test.State.Executions).Phase);
        Assert.Equal(Port, test.Ledger.FindCarrier(Carrier)!.Location);
        Assert.Empty(test.Ledger.CarrierReservations);
        Assert.Equal(PortRecovery.Clear, test.Equipment.LoadPorts[0].Recovery);
        Assert.Equal(CanonicalJson.Hash(test.Engine.GetCheckpoint()), CanonicalJson.Hash(test.Replay()));
    }

    [Fact]
    public void ReplayedReleaseForAnOlderReservationDoesNotReleaseANewerOrder()
    {
        var test = new Fixture();
        test.Request("in", Carrier, Stock, Port, 0, 30);
        test.Engine.RunUntil(new(30));
        var old = Assert.Single(test.Ledger.UsedCarrierReservations);
        test.Request("out", Carrier, Port, Stock, 31, 50);
        test.Submit("release-old", "test.release-carrier", old, 32);
        test.Engine.RunUntil(new(34));

        Assert.Equal(CommitOutcome.Rejected, test.Records.Single(r => r.Trigger?.Command.CommandId == "release-old").Outcome);
        Assert.NotEqual(old, Assert.Single(test.Ledger.CarrierReservations).ReservationId);
        test.Engine.RunUntil(new(100));
        Assert.Empty(test.Ledger.CarrierReservations);
        Assert.Equal(Stock, test.Ledger.FindCarrier(Carrier)!.Location);
    }

    private sealed class Fixture
    {
        private readonly Journal _journal = new();
        private readonly Reducer _reducer;
        public SimulationEngine Engine { get; }
        public List<CommitRecord> Records => _journal.Records;
        public MaterialState Ledger => Read<MaterialState>(MaterialModule.StateKey);
        public AmhsState State => Read<AmhsState>(AmhsModule.StateKey);
        public EquipmentState Equipment => Read<EquipmentState>(EquipmentState.Key(Tool));

        public Fixture()
        {
            var material = new MaterialModule();
            var equipment = new EquipmentModule(material);
            var amhs = new AmhsModule(material, equipment);
            var handlers = material.Handlers.Concat(equipment.Handlers).Concat(amhs.Handlers)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            handlers.Add("test.release-carrier", new ReleaseOldReservation(material));
            _reducer = new(material, new EquipmentReducer(), amhs);
            var manifest = new RunManifest(1, CanonicalJson.Hash("amhs-test"), CanonicalJson.Hash(SimulationState.Empty),
                SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm, 74, "us", 1000, 100);
            Engine = new SimulationEngine(manifest, _journal, handlers, _reducer);
            Submit("seed", MaterialModule.SeedCommand, new MaterialSeed(
                [new CarrierRecord(Carrier, 25, Stock), new CarrierRecord(new CarrierId("other"), 25, OtherStock)],
                [new WaferRecord(new WaferId("w"), new WaferLocation(WaferLocationKind.CarrierSlot, Carrier.Value, "", 3))],
                [], [Stock, OtherStock, Port, Vehicle]), 0, EventPhase.Completion);
            Submit("tool", EquipmentCommands.Configure,
                new EquipmentDefinition(Tool, [new ChamberDefinition(new ChamberId("c"), 1, [new("r", new(1), new(2))])],
                    [new LoadPortDefinition(PortId)], [], [], ["r"]), 0, EventPhase.Completion);
            Submit("ring", AmhsCommands.Configure, new AmhsDefinition(Vehicle.Owner, ["s", "e"], "s", new(10),
                [new(Stock, "s"), new(OtherStock, "s"), new(Port, "e", new E84PortTarget(Tool, PortId))]),
                0, EventPhase.Completion);
        }

        public void Request(string id, CarrierId carrier, CarrierLocation from, CarrierLocation to, long at, long timeout) =>
            Submit(id, AmhsCommands.Request, new RequestTransport(id, carrier, from, to, new(timeout), new(2), new(2), new(5)), at);

        public void Submit<T>(string id, string type, T payload, long at, EventPhase phase = EventPhase.Domain) =>
            Engine.Submit(new(id, type, 1, "test", "test", new(at), phase,
                CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(payload))));

        public SimulationCheckpoint Replay() => SimulationReplay.Restore(null, Records, _reducer);

        private T Read<T>(string key) => CanonicalJson.Deserialize<T>(Engine.GetCheckpoint().State.Get(key)!.Value);
    }

    private sealed class ReleaseOldReservation(MaterialModule material) : ICommandHandler<string>
    {
        public void Plan(string token, IReadView view, ITransitionDraft draft)
        {
            if (material.ReleaseCarrierReservation(view, draft, token, Carrier, Port) is { } reason)
                draft.Reject(reason);
        }
    }

    private sealed class Reducer(MaterialModule material, EquipmentReducer equipment, AmhsModule amhs) : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state) =>
            amhs.Apply(fact, equipment.Apply(fact, material.Apply(fact, state)));
    }

    private sealed class Journal : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash("amhs-test"));
        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            return Position = new(record.CommitSequence, CanonicalJson.Hash(record));
        }
    }
}
