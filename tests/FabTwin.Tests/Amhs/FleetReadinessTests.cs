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

    private sealed class Reducer(MaterialModule material, EquipmentReducer equipment, FleetModule fleet) : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state) =>
            fleet.Apply(fact, equipment.Apply(fact, material.Apply(fact, state)));
    }
}
