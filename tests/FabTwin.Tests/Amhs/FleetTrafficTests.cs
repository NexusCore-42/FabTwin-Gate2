using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using Xunit;
using static FabTwin.Tests.Amhs.FleetAssignmentTests;

namespace FabTwin.Tests.Amhs;

public sealed class FleetTrafficTests
{
    private static readonly SimDuration SegmentDuration = new(10);
    private static readonly SimTime RequestTime = new(1);

    [Theory]
    [InlineData(false, "north", "n-e")]
    [InlineData(true, "south", "s-w")]
    public void TrafficContentionKeepsWaitingVehiclePhysicallyPlacedAndProgressesOnRelease(
        bool sharedZone, string waitingNode, string waitingSegment)
    {
        var scenario = CreateContention(sharedZone, capacity: 1);
        var batches = new List<FactBatch>();
        using var subscription = scenario.Engine.Events.Subscribe(batches.Add);
        scenario.Engine.RunUntil(RequestTime);

        var waiting = Vehicle(scenario, "oht-b");
        Assert.Equal(FleetMotion.WaitingForTraffic, waiting.Motion);
        Assert.Equal(waitingNode, waiting.Node);
        Assert.Null(waiting.Permit);
        Assert.Null(waiting.Segment);
        Assert.Equal("n-e", Vehicle(scenario, "oht-a").Permit?.SegmentId);

        var releaseTime = RequestTime + SegmentDuration;
        scenario.Engine.RunUntil(new(releaseTime.Microseconds - 1));
        Assert.Null(Vehicle(scenario, "oht-b").Permit);
        Assert.Single(Entered(scenario));

        scenario.Engine.RunUntil(releaseTime);
        var granted = Vehicle(scenario, "oht-b");
        Assert.Equal(waitingSegment, granted.Segment);
        Assert.Equal(releaseTime, granted.Permit?.EnteredAt);
        Assert.Null(granted.Node);
        Assert.Null(Vehicle(scenario, "oht-a").Permit);

        var movement = scenario.Records.SelectMany(record => record.Facts)
            .Where(fact => fact.Type is FleetModule.SegmentEnteredFact or FleetModule.SegmentExitedFact).ToArray();
        Assert.Equal([FleetModule.SegmentEnteredFact, FleetModule.SegmentExitedFact, FleetModule.SegmentEnteredFact],
            movement.Select(fact => fact.Type).ToArray());
        Assert.Equal(movement[1].OccurredAt, movement[2].OccurredAt);
        Assert.All(batches, AssertCapacity);
        scenario.AssertReplay();

        var repeated = CreateContention(sharedZone, capacity: 1);
        repeated.Engine.RunUntil(RequestTime);
        repeated.Engine.RunUntil(new(releaseTime.Microseconds - 1));
        repeated.Engine.RunUntil(releaseTime);
        Assert.Equal(CanonicalJson.Hash(scenario.Records), CanonicalJson.Hash(repeated.Records));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfiguredCapacityAboveOneAllowsBothVehiclesToEnter(bool sharedZone)
    {
        var scenario = CreateContention(sharedZone, capacity: 2);
        var batches = new List<FactBatch>();
        using var subscription = scenario.Engine.Events.Subscribe(batches.Add);
        scenario.Engine.RunUntil(RequestTime);

        Assert.Equal(2, Entered(scenario).Count());
        Assert.All(scenario.State.Vehicles, vehicle =>
        {
            Assert.Null(vehicle.Node);
            Assert.Equal(RequestTime, vehicle.Permit?.EnteredAt);
            Assert.Equal(vehicle.Segment, vehicle.Permit?.SegmentId);
        });
        Assert.All(batches, AssertCapacity);
        scenario.AssertReplay();
    }

    [Fact]
    public void SameTimeFaultPreventsWaitingVehicleFromUsingNewlyReleasedCapacity()
    {
        var scenario = CreateContention(sharedZone: true, capacity: 1);
        var releaseTime = RequestTime + SegmentDuration;
        scenario.Submit("fault-waiting", FleetCommands.SetHealth, new SetFleetHealth("oht-b", FleetHealth.Faulted),
            releaseTime.Microseconds, EventPhase.Availability);
        scenario.Engine.RunUntil(releaseTime);

        var waiting = Vehicle(scenario, "oht-b");
        Assert.Equal(FleetHealth.Faulted, waiting.Health);
        Assert.Equal("south", waiting.Node);
        Assert.Null(waiting.Permit);
        Assert.Single(Entered(scenario));
        var released = Assert.Single(scenario.Records, record =>
            record.Facts.Any(fact => fact.Type == FleetModule.SegmentExitedFact));
        var fault = scenario.ExecutionCommit("fault-waiting");
        Assert.Equal(CommitOutcome.Applied, fault.Outcome);
        Assert.Equal(releaseTime, released.Now);
        Assert.Equal(releaseTime, fault.Now);
        Assert.True(released.CommitSequence < fault.CommitSequence);
        scenario.AssertReplay();
    }

    private static Fixture CreateContention(bool sharedZone, int capacity)
    {
        var definition = new FleetDefinition(
            [new("oht-a", "north"), new("oht-b", sharedZone ? "south" : "north")],
            [new("north", 3), new("east", 3), new("south", 3), new("west", 3)],
            [new("n-e", "north", "east", SegmentDuration, sharedZone ? 1 : capacity, sharedZone ? "crossing" : null),
                new("e-s", "east", "south", SegmentDuration, 1),
                new("s-w", "south", "west", SegmentDuration, 1, sharedZone ? "crossing" : null),
                new("w-n", "west", "north", SegmentDuration, 1)],
            sharedZone ? [new("crossing", capacity)] : [],
            [new(StockA, "east"), new(StockB, sharedZone ? "west" : "east"),
                new(PortA, "south", new E84PortTarget(Tool, new(PortA.Owner))),
                new(PortB, "north", new E84PortTarget(Tool, new(PortB.Owner)))]);
        var scenario = new Fixture(definition);
        scenario.Request("low", "low", Second, StockB, PortB, priority: 1);
        scenario.Request("high", "high", First, StockA, PortA, priority: 9);
        return scenario;
    }

    private static FleetVehicle Vehicle(Fixture fixture, string id) =>
        fixture.State.Vehicles.Single(vehicle => vehicle.Id == id);

    private static IEnumerable<FabTwin.Contracts.Fact> Entered(Fixture fixture) =>
        fixture.Records.SelectMany(record => record.Facts).Where(fact => fact.Type == FleetModule.SegmentEnteredFact);

    private static void AssertCapacity(FactBatch batch)
    {
        if (batch.State.Get(FleetModule.StateKey) is not { } payload)
            return;
        var fleet = CanonicalJson.Deserialize<FleetState>(payload);
        Assert.All(fleet.Vehicles, vehicle =>
        {
            Assert.NotEqual(vehicle.Node is null, vehicle.Segment is null);
            Assert.Equal(vehicle.Segment, vehicle.Permit?.SegmentId);
        });
        Assert.All(fleet.Definition.Nodes, node =>
            Assert.InRange(fleet.Vehicles.Count(vehicle => vehicle.Node == node.Id), 0, node.Capacity));
        Assert.All(fleet.Definition.Segments, segment =>
            Assert.InRange(fleet.Vehicles.Count(vehicle => vehicle.Segment == segment.Id), 0, segment.Capacity));
        Assert.All(fleet.Definition.Zones, zone =>
            Assert.InRange(fleet.Vehicles.Count(vehicle => vehicle.Permit is { } permit && permit.Zones.Contains(zone.Id, StringComparer.Ordinal)), 0, zone.Capacity));
    }
}
