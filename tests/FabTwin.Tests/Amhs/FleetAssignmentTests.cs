using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Amhs;

public sealed class FleetAssignmentTests
{
    internal static readonly EquipmentId Tool = new("fleet-tool");
    internal static readonly CarrierId First = new("first");
    internal static readonly CarrierId Second = new("second");
    internal static readonly CarrierLocation StockA = new(CarrierLocationKind.StockerSlot, "stock", 1);
    internal static readonly CarrierLocation StockB = new(CarrierLocationKind.StockerSlot, "stock", 2);
    internal static readonly CarrierLocation PortA = new(CarrierLocationKind.LoadPort, "port-a", 1);
    internal static readonly CarrierLocation PortB = new(CarrierLocationKind.LoadPort, "port-b", 1);
    private static readonly WaferLocation WaferSlot = new(WaferLocationKind.CarrierSlot, First.Value, "", 3);

    [Fact]
    public void IndependentOrdersReceiveDistinctNearestVehiclesAndMaterialReservations()
    {
        var test = new Fixture(new FleetVehicleDefinition("oht-b", "south"), new("oht-a", "north"));
        test.Request("request-a", "order-a", First, StockA, PortA);
        test.Request("request-b", "order-b", Second, StockB, PortB);

        test.Engine.RunUntil(new(1));

        Assert.Equal(2, test.State.Vehicles.Length);
        Assert.Equal("oht-a", test.VehicleFor("order-a"));
        Assert.Equal("oht-b", test.VehicleFor("order-b"));
        Assert.All(test.State.Vehicles, vehicle =>
        {
            var execution = Assert.Single(test.State.Executions, item => item.VehicleId == vehicle.Id);
            Assert.Equal(execution.Id, vehicle.ExecutionId);
        });
        Assert.Equal(2, test.Ledger.CarrierReservations.Length);
        Assert.Contains(test.Ledger.CarrierReservations, reservation =>
            reservation.Carrier == First && reservation.Vehicle == VehicleSlot("oht-a") &&
            reservation.Source == StockA && reservation.Destination == PortA);
        Assert.Contains(test.Ledger.CarrierReservations, reservation =>
            reservation.Carrier == Second && reservation.Vehicle == VehicleSlot("oht-b") &&
            reservation.Source == StockB && reservation.Destination == PortB);
        Assert.Equal(WaferSlot, Assert.Single(test.Ledger.Wafers).Location);
        test.AssertReplay();
    }

    [Fact]
    public void EqualTravelTimesUseVehicleIdAndReplayingTheSameInputGivesIdenticalCommits()
    {
        var firstRun = Run();
        var secondRun = Run();

        Assert.Equal("oht-a", firstRun.VehicleFor("order"));
        Assert.Null(firstRun.State.Vehicles.Single(vehicle => vehicle.Id == "oht-z").ExecutionId);
        Assert.Equal(CanonicalJson.Hash(firstRun.Records), CanonicalJson.Hash(secondRun.Records));
        firstRun.AssertReplay();

        static Fixture Run()
        {
            var test = new Fixture(new FleetVehicleDefinition("oht-z", "north"), new("oht-a", "north"));
            test.Request("request", "order", First, StockA, PortA);
            test.Engine.RunUntil(new(1));
            return test;
        }
    }

    [Fact]
    public void SameTimeRequestsUsePriorityAndABusyVehicleCannotReceiveASecondOrder()
    {
        var test = new Fixture(new FleetVehicleDefinition("oht", "north"));
        test.Request("lower", "lower", First, StockA, PortA, priority: 1);
        test.Request("higher", "higher", Second, StockB, PortB, priority: 9);

        test.Engine.RunUntil(new(1));

        var execution = Assert.Single(test.State.Executions);
        Assert.Equal("higher", execution.Demand.OrderId);
        Assert.Equal("oht", execution.VehicleId);
        Assert.Equal(execution.Id, Assert.Single(test.State.Vehicles).ExecutionId);
        Assert.Equal(Second, Assert.Single(test.Ledger.CarrierReservations).Carrier);
        test.AssertReplay();
    }

    [Fact]
    public void SameTimeHealthChangeExcludesTheCloserVehicleBeforeAssignment()
    {
        var test = new Fixture(new FleetVehicleDefinition("near", "north"), new("far", "south"));
        test.Request("request", "order", First, StockA, PortA);
        test.Submit("fault", FleetCommands.SetHealth, new SetFleetHealth("near", FleetHealth.Faulted),
            1, EventPhase.Availability);

        test.Engine.RunUntil(new(1));

        var near = test.State.Vehicles.Single(vehicle => vehicle.Id == "near");
        Assert.Equal(FleetHealth.Faulted, near.Health);
        Assert.Null(near.ExecutionId);
        Assert.Equal("far", test.VehicleFor("order"));
        Assert.Equal(VehicleSlot("far"), Assert.Single(test.Ledger.CarrierReservations).Vehicle);
        test.AssertReplay();
    }

    [Fact]
    public void DuplicateOrderAndConcurrentDemandForTheSameCarrierAreRejected()
    {
        var test = new Fixture(new FleetVehicleDefinition("oht-a", "north"), new("oht-b", "south"));
        test.Request("original", "order-a", First, StockA, PortA);
        test.Request("duplicate-id", "order-a", Second, StockB, PortB);
        test.Request("competing-carrier", "order-b", First, StockA, PortB);

        test.Engine.RunUntil(new(1));

        Assert.Equal(CommitOutcome.Applied, test.ExecutionCommit("original").Outcome);
        Assert.Equal(CommitOutcome.Rejected, test.ExecutionCommit("duplicate-id").Outcome);
        Assert.Equal(CommitOutcome.Rejected, test.ExecutionCommit("competing-carrier").Outcome);
        Assert.Equal("order-a", Assert.Single(test.State.Executions).Demand.OrderId);
        Assert.Equal(First, Assert.Single(test.Ledger.CarrierReservations).Carrier);
        Assert.Null(test.State.Vehicles.Single(vehicle => vehicle.Id == "oht-b").ExecutionId);
        test.AssertReplay();
    }

    private static CarrierLocation VehicleSlot(string vehicle) => new(CarrierLocationKind.Oht, vehicle, 1);

    internal sealed class Fixture
    {
        private readonly Journal _journal = new();
        private readonly Reducer _reducer;

        public SimulationEngine Engine { get; }
        public FleetState State => Read<FleetState>(FleetModule.StateKey);
        public MaterialState Ledger => Read<MaterialState>(MaterialModule.StateKey);
        public McsState Orders => Read<McsState>(McsModule.StateKey);
        public EquipmentState Equipment => Read<EquipmentState>(EquipmentState.Key(Tool));
        public IReadOnlyList<CommitRecord> Records => _journal.Records;

        public Fixture(params FleetVehicleDefinition[] vehicles)
            : this(false, vehicles)
        {
        }

        public Fixture(bool withMcs, FleetVehicleDefinition[] vehicles)
            : this(new FleetDefinition([.. vehicles],
                [new("north", 2), new("east", 2), new("south", 2), new("west", 2)],
                [new("n-e", "north", "east", new(10), 1), new("e-s", "east", "south", new(10), 1),
                    new("s-w", "south", "west", new(10), 1), new("w-n", "west", "north", new(10), 1)], [],
                [new(StockA, "north"), new(StockB, "south"),
                    new(PortA, "east", new E84PortTarget(Tool, new(PortA.Owner))),
                    new(PortB, "west", new E84PortTarget(Tool, new(PortB.Owner)))]), withMcs)
        {
        }

        public Fixture(FleetDefinition definition, bool withMcs = false, IReadOnlyList<CarrierRecord>? carriers = null)
        {
            var material = new MaterialModule();
            var equipment = new EquipmentModule(material);
            var fleet = new FleetModule(material, equipment);
            var handlers = material.Handlers.Concat(equipment.Handlers).Concat(fleet.Handlers)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var mcs = withMcs ? new McsModule(fleet) : null;
            if (mcs is not null)
                foreach (var (command, handler) in mcs.Handlers)
                    handlers.Add(command, handler);
            _reducer = new(material, new EquipmentReducer(), fleet, mcs);
            var manifest = new RunManifest(1, CanonicalJson.Hash("fleet-assignment-test"), CanonicalJson.Hash(SimulationState.Empty),
                SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm, 74, "us", 1000, 100);
            Engine = new SimulationEngine(manifest, _journal, handlers, _reducer,
                dispatchPlanners: mcs is null ? [fleet] : [mcs, fleet]);

            Submit("material", MaterialModule.SeedCommand, new MaterialSeed(
                carriers is null ? [new(First, 25, StockA), new(Second, 25, StockB)] : [.. carriers],
                [new(new("wafer"), WaferSlot)], [],
                [.. definition.Endpoints.Select(endpoint => endpoint.Location),
                    .. definition.Vehicles.Select(vehicle => VehicleSlot(vehicle.Id))]), 0, EventPhase.Completion);
            Submit("equipment", EquipmentCommands.Configure,
                new EquipmentDefinition(Tool, [new ChamberDefinition(new ChamberId("c"), 1, [new("r", new(1), new(2))])],
                    [new LoadPortDefinition(new(PortA.Owner)), new LoadPortDefinition(new(PortB.Owner))], [], [], ["r"]),
                0, EventPhase.Completion);
            Submit("configure-fleet", FleetCommands.Configure, definition, 0, EventPhase.Completion);
        }

        public void Request(string id, string order, CarrierId carrier, CarrierLocation source, CarrierLocation destination,
            int priority = 0) =>
            Submit(id, FleetCommands.Request, new TransportDemand(order, carrier, source, destination, priority,
                new(100), new(2), new(2), new(5)), 1);

        public void Submit<T>(string id, string type, T body, long time, EventPhase phase = EventPhase.Domain,
            string? correlationId = null) =>
            Engine.Submit(new(id, type, 1, "test", "test", new(time), phase,
                CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(body)), CorrelationId: correlationId));

        public string VehicleFor(string order) =>
            State.Executions.Single(execution => execution.Demand.OrderId == order).VehicleId;

        public CommitRecord ExecutionCommit(string commandId) =>
            Records.Single(record => record.Trigger?.Command.CommandId == commandId);

        public void AssertReplay() =>
            Assert.Equal(CanonicalJson.Hash(Engine.GetCheckpoint()),
                CanonicalJson.Hash(SimulationReplay.Restore(null, Records, _reducer)));

        private T Read<T>(string key) => CanonicalJson.Deserialize<T>(Engine.GetCheckpoint().State.Get(key)!.Value);
    }

    private sealed class Reducer(MaterialModule material, EquipmentReducer equipment, FleetModule fleet, McsModule? mcs)
        : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state)
        {
            var next = fleet.Apply(fact, equipment.Apply(fact, material.Apply(fact, state)));
            return mcs is null ? next : mcs.Apply(fact, next);
        }
    }

    internal sealed class Journal(string genesis = "fleet-assignment-test") : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash(genesis));

        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            return Position = new(record.CommitSequence, CanonicalJson.Hash(record));
        }
    }
}
