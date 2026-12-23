using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using FabTwin.Simulation;
using FabTwin.Tests.Integration;
using Xunit;
using static FabTwin.Tests.Amhs.FleetAssignmentTests;
using Fact = FabTwin.Contracts.Fact;

namespace FabTwin.Tests.Amhs;

public sealed class FleetReadinessTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void ClosedNodeCycleNeedsExhaustedCapacityAndNoEffectiveFutureRelease(int capacity, bool deadlocked)
    {
        var definition = new FleetDefinition(
            [new("a", "east"), new("b", "west")],
            [new("east", capacity), new("west", capacity)],
            [new("out", "east", "west", new(10), 1), new("back", "west", "east", new(10), 1)], [],
            [new(StockA, "east"), new(StockB, "west"),
                new(PortA, "west", new E84PortTarget(Tool, new(PortA.Owner))),
                new(PortB, "east", new E84PortTarget(Tool, new(PortB.Owner)))]);
        var sim = new Fixture(definition);
        sim.Request("a", "a", First, StockA, PortA);
        sim.Request("b", "b", Second, StockB, PortB);
        sim.Engine.RunUntil(new(5));
        var report = FleetReadiness.Analyze(sim.State, sim.Ledger, sim.Engine.GetCheckpoint().Pending);
        Assert.Equal(deadlocked, report.HasClosedCycle);
        // The fixture drives real vehicle commands. Add only the empty MES projection.
        var snapshot = sim.Engine.GetCheckpoint();
        var mes = new FabTwin.Cim.Mes.MesState([], []);
        var state = snapshot.State.Set(FabTwin.Cim.Mes.MesModule.StateKey,
            JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(mes)));
        var summary = FabTwin.Cli.ProductionStateClassifier.Evaluate(snapshot with { State=state });
        Assert.Equal(deadlocked ? "Deadlocked" : "ResourceBlocked",summary.State);
        Assert.Equal(!deadlocked, report.HasReleaseScheduled);
        if (deadlocked)
        {
            Assert.Equal(["a", "b"], Assert.Single(report.Cycles).Vehicles.ToArray());
            Assert.Equal(2, report.Traffic.Length);
            Assert.All(report.Traffic, wait => Assert.Equal("node", Assert.Single(wait.Blockers).Kind));
        }
        else
            Assert.Empty(report.Cycles);
        sim.AssertReplay();
    }

    [Fact]
    public void StorageExchangeCycleIsDiagnosedWithoutAssigningAVehicle()
    {
        var sim = new Fixture(new FleetVehicleDefinition("oht", "north"));
        sim.Request("a", "a", First, StockA, StockB);
        sim.Request("b", "b", Second, StockB, StockA);
        sim.Engine.RunUntil(new(5));
        var report = FleetReadiness.Analyze(sim.State, sim.Ledger, sim.Engine.GetCheckpoint().Pending);
        Assert.True(report.HasClosedCycle);
        Assert.Equal(["a", "b"], Assert.Single(report.Cycles).Orders.ToArray());
        Assert.Equal(2, report.Storage.Length);
        Assert.Empty(sim.State.Executions);
        Assert.Empty(sim.Ledger.CarrierReservations);
        Assert.Equal(StockA, sim.Ledger.FindCarrier(First)!.Location);
        Assert.Equal(StockB, sim.Ledger.FindCarrier(Second)!.Location);
        sim.AssertReplay();
    }

    [Fact]
    public void UnrelatedFutureEventDoesNotMaskAClosedTrafficCycle()
    {
        var sim = CrossingOrders();
        sim.Submit("unrelated-tool-control", EquipmentCommands.ChangeControl,
            new SetEquipmentControl(Tool, EquipmentControl.Local), 50, EventPhase.Availability);
        sim.Engine.RunUntil(new(5));

        Assert.Contains(sim.Engine.GetCheckpoint().Pending, item => item.Command.CommandId == "unrelated-tool-control");
        var report = Diagnose(sim);
        Assert.False(report.HasReleaseScheduled);
        Assert.True(report.HasClosedCycle);
        sim.AssertReplay();
    }

    [Fact]
    public void StaleRecoveryDoesNotMaskAClosedTrafficCycle()
    {
        var sim = CrossingOrders();
        sim.Engine.RunUntil(new(5));
        var current = sim.State.Executions.Single(work => work.Demand.OrderId == "a");
        sim.Submit("stale-recovery", FleetCommands.Recover,
            new RecoverFleetTransport("a", sim.Ledger.FindCarrier(First)!.Location, new(30), current.Version - 1), 30);

        var report = Diagnose(sim);
        Assert.False(report.HasReleaseScheduled);
        Assert.True(report.HasClosedCycle);
        sim.Engine.RunUntil(new(30));
        Assert.Equal(CommitOutcome.Rejected, sim.ExecutionCommit("stale-recovery").Outcome);
        sim.AssertReplay();
    }

    [Fact]
    public void ScheduledArrivalReleasesTheActualSegmentBlockingAnotherVehicle()
    {
        var sim = CrossingOrders(CrossingDefinition() with
        {
            Vehicles = [new("a", "east"), new("b", "east")],
            Nodes = [new("east", 2), new("west", 2)],
            Endpoints = [new(StockA, "east"), new(StockB, "east"),
                new(PortA, "west", new E84PortTarget(Tool, new(PortA.Owner))),
                new(PortB, "west", new E84PortTarget(Tool, new(PortB.Owner)))]
        });
        sim.Engine.RunUntil(new(5));

        var report = Diagnose(sim);
        var wait = Assert.Single(report.Traffic);
        Assert.Equal("b", wait.VehicleId);
        var blocker = Assert.Single(wait.Blockers);
        Assert.Equal("out", blocker.ResourceId);
        Assert.Equal(["a"], blocker.Owners.ToArray());
        Assert.True(report.HasReleaseScheduled);
        Assert.False(report.HasClosedCycle);
        sim.Engine.RunUntil(new(13));
        Assert.Equal(FleetMotion.Moving, sim.State.Vehicles.Single(vehicle => vehicle.Id == "b").Motion);
        sim.AssertReplay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndependentVehicleWorkOrFaultDoesNotMaskTheClosedCycle(bool fault)
    {
        var independentCarrier = new CarrierId("independent");
        var independentSource = new CarrierLocation(CarrierLocationKind.StockerSlot, "stock", 3);
        var independentDestination = new CarrierLocation(CarrierLocationKind.BufferSlot, "buffer", 1);
        var crossing = CrossingDefinition();
        var sim = CrossingOrders(crossing with
        {
            Vehicles = [.. crossing.Vehicles, new("c", "south")],
            Nodes = [.. crossing.Nodes, new("south", 1), new("north", 1)],
            Segments = [.. crossing.Segments, new("side-in", "west", "south", new(8), 1),
                new("independent", "south", "north", new(10), 1), new("side-out", "north", "west", new(8), 1)],
            Endpoints = [.. crossing.Endpoints, new(independentSource, "south"), new(independentDestination, "north")]
        }, [new(First, 25, StockA), new(Second, 25, StockB), new(independentCarrier, 25, independentSource)]);
        sim.Request("independent", "independent", independentCarrier, independentSource, independentDestination);
        if (fault)
            sim.Submit("fault", FleetCommands.SetHealth, new SetFleetHealth("c", FleetHealth.Faulted), 4, EventPhase.Availability);
        sim.Engine.RunUntil(new(5));

        var independent = sim.State.Vehicles.Single(vehicle => vehicle.Id == "c");
        Assert.Equal(fault ? FleetMotion.RecoveryRequired : FleetMotion.Moving, independent.Motion);
        Assert.NotNull(independent.Permit);
        Assert.DoesNotContain(sim.Engine.GetCheckpoint().Pending, item => item.Command.Type == FleetCommands.Recover);
        var report = Diagnose(sim);
        Assert.True(report.HasClosedCycle);
        Assert.False(report.HasReleaseScheduled);
        Assert.Equal(["a", "b"], Assert.Single(report.Cycles).Vehicles.ToArray());
        sim.AssertReplay();
    }

    [Fact]
    public void SnapshotAndReplayRebuildInFlightTrafficAndCheckEachCommittedBatch()
    {
        using var files = new IntegrationFixture();
        var sim = new Fixture(new FleetVehicleDefinition("oht", "north"));
        sim.Request("request", "order", First, StockA, PortA);
        sim.Engine.RunUntil(new(5));
        var checkpoint = sim.Engine.GetCheckpoint();
        var journalCount = sim.Records.Count;
        var position = new JournalPosition(checkpoint.CommitSequence, CanonicalJson.Hash(sim.Records[^1]));
        var store = new JsonSnapshotStore(files.At("fleet-snapshot.json"));
        store.Save(checkpoint, position);
        var before = store.Load();
        Assert.Equal(CanonicalJson.Hash(checkpoint), CanonicalJson.Hash(before.Checkpoint));
        Assert.NotNull(Assert.Single(sim.State.Vehicles).Permit);
        Assert.Equal(new CarrierLocation(CarrierLocationKind.Oht, "oht", 1), sim.Ledger.FindCarrier(First)!.Location);

        sim.Engine.RunUntil(new(60));
        var material = new MaterialModule();
        var reducer = new Reducer(material, new EquipmentReducer(), new FleetModule(material, new EquipmentModule(material)));
        int checkedBatches = 0;
        var seed = ReadMaterial(checkpoint.State);
        var restored = SimulationReplay.Restore(before.Checkpoint, sim.Records.Skip(journalCount), reducer, (commit, state) =>
        {
            if (commit.Facts.IsEmpty)
                return;
            checkedBatches++;
            var fleet = CanonicalJson.Deserialize<FleetState>(state.Get(FleetModule.StateKey)!.Value);
            Assert.Empty(FleetReadiness.Check(fleet, ReadMaterial(state), seed));
        });
        Assert.True(checkedBatches > 2);
        Assert.Equal(CanonicalJson.Hash(sim.Engine.GetCheckpoint()), CanonicalJson.Hash(restored));
    }

    private static MaterialState ReadMaterial(SimulationState state) =>
        CanonicalJson.Deserialize<MaterialState>(state.Get(MaterialModule.StateKey)!.Value);

    private static FleetWaitReport Diagnose(Fixture fixture) =>
        FleetReadiness.Analyze(fixture.State, fixture.Ledger, fixture.Engine.GetCheckpoint().Pending);

    private static Fixture CrossingOrders(FleetDefinition? definition = null, IReadOnlyList<CarrierRecord>? carriers = null)
    {
        var fixture = new Fixture(definition ?? CrossingDefinition(), carriers: carriers);
        fixture.Request("a", "a", First, StockA, PortA);
        fixture.Request("b", "b", Second, StockB, PortB);
        return fixture;
    }

    private static FleetDefinition CrossingDefinition() => new(
        [new("a", "east"), new("b", "west")], [new("east", 1), new("west", 1)],
        [new("out", "east", "west", new(10), 1), new("back", "west", "east", new(10), 1)], [],
        [new(StockA, "east"), new(StockB, "west"), new(PortA, "west", new E84PortTarget(Tool, new(PortA.Owner))),
            new(PortB, "east", new E84PortTarget(Tool, new(PortB.Owner)))]);

    private sealed class Reducer(MaterialModule material, EquipmentReducer equipment, FleetModule fleet) : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state) =>
            fleet.Apply(fact, equipment.Apply(fact, material.Apply(fact, state)));
    }
}
