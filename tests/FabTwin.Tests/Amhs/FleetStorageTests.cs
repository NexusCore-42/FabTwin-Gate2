using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using Xunit;
using static FabTwin.Tests.Amhs.FleetAssignmentTests;

namespace FabTwin.Tests.Amhs;

public sealed class FleetStorageTests
{
    [Fact]
    public void CompetingOrdersDoNotOverbookTheLastDestinationSlot()
    {
        var test = new Fixture(new FleetVehicleDefinition("oht-a", "north"), new("oht-b", "south"));
        test.Request("low", "low", First, StockA, PortA, 1);
        test.Request("high", "high", Second, StockB, PortA, 9);
        test.Engine.RunUntil(new(1));

        Assert.Equal("high", Assert.Single(test.State.Executions).Demand.OrderId);
        Assert.Equal(PortA, Assert.Single(test.Ledger.CarrierReservations).Destination);
        var waiting = Assert.Single(FleetModule.StorageWaits(test.State, test.Ledger));
        Assert.Equal("low", waiting.OrderId);
        Assert.Equal("destination-reserved", waiting.Reason);
        Assert.Equal("high", Assert.Single(waiting.BlockingOrders));
        test.AssertReplay();
    }

    [Fact]
    public void UnavailableDestinationKeepsLoadedVehicleAndItsOccupiedTrack()
    {
        var test = new Fixture(new FleetVehicleDefinition("oht", "north"));
        test.Request("move", "move", First, StockA, PortA);
        test.Submit("invalid", FleetCommands.SetEndpoint, new SetFleetEndpoint(PortA, false), 5, EventPhase.Availability);
        test.Engine.RunUntil(new(30));

        var work = Assert.Single(test.State.Executions);
        var vehicle = Assert.Single(test.State.Vehicles);
        Assert.Equal(FleetPhase.RecoveryRequired, work.Phase);
        Assert.Equal("n-e", vehicle.Segment);
        Assert.Equal(new CarrierLocation(CarrierLocationKind.Oht, vehicle.Id, 1), test.Ledger.FindCarrier(First)!.Location);
        Assert.Equal(work.ReservationId, Assert.Single(test.Ledger.CarrierReservations).ReservationId);
        Assert.DoesNotContain(test.Records.SelectMany(record => record.Facts), fact => fact.Type == FleetModule.SegmentExitedFact);
        test.AssertReplay();
    }
}
