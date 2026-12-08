using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;
using Xunit;
using static FabTwin.Tests.Amhs.FleetAssignmentTests;

namespace FabTwin.Tests.Amhs;

public sealed class FleetRecoveryTests
{
    [Fact]
    public void LoadedTrackFaultKeepsCustodyWhileOtherVehicleMovesAndResumesRemainingTime()
    {
        var sim = new Fixture(true, [new("near", "north"), new("other", "south")]);
        Request(sim, "a", First, StockA, PortA);
        Request(sim, "b", Second, StockB, PortB);
        sim.Submit("fault", FleetCommands.SetHealth, new SetFleetHealth("near", FleetHealth.Faulted), 5, EventPhase.Availability);
        sim.Engine.RunUntil(new(20));

        var paused = sim.State.Executions.Single(item => item.Demand.OrderId == "a");
        Assert.Equal(FleetPhase.RecoveryRequired, paused.Phase);
        Assert.Equal("n-e", sim.State.Vehicles.Single(item => item.Id == "near").Segment);
        Assert.Equal(Slot("near"), sim.Ledger.FindCarrier(First)!.Location);
        Assert.Equal(PortB, sim.Ledger.FindCarrier(Second)!.Location);
        Assert.Equal(8, paused.RemainingTravel.Microseconds);

        sim.Submit("repair", FleetCommands.SetHealth, new SetFleetHealth("near", FleetHealth.Available), 21, EventPhase.Availability);
        sim.Submit("recover", FleetCommands.Recover, new RecoverFleetTransport("a", Slot("near"), new(40), paused.Version), 22);
        sim.Engine.RunUntil(new(50));
        Assert.Equal(PortA, sim.Ledger.FindCarrier(First)!.Location);
        Assert.Equal(new SimTime(37), sim.State.Executions.Single(item => item.Demand.OrderId == "a").FinishedAt);
        Assert.Empty(sim.Ledger.CarrierReservations);
        Assert.All(sim.Orders.Orders, item => Assert.Equal(TransportOrderStatus.Completed, item.Status));
        sim.AssertReplay();
    }

    [Fact]
    public void PrePickupReassignmentRetiresOldAttemptAndRejectsLateCancellation()
    {
        var sim = new Fixture(true, [new("first-oht", "north"), new("second-oht", "west")]);
        Request(sim, "a", First, StockA, PortA);
        sim.Submit("fault", FleetCommands.SetHealth, new SetFleetHealth("first-oht", FleetHealth.Faulted), 2, EventPhase.Availability);
        sim.Engine.RunUntil(new(2));
        var original = Assert.Single(sim.Orders.Orders);

        sim.Submit("reassign", McsCommands.Reassign,
            new TransportInterventionRequest("a", original.Version, original.ExecutionId, "Fault before pickup."), 3);
        sim.Submit("stale-cancel", McsCommands.Cancel,
            new TransportInterventionRequest("a", ExpectedExecutionId: original.ExecutionId), 4);
        sim.Engine.RunUntil(new(60));
        Assert.Equal(CommitOutcome.Applied, sim.ExecutionCommit("reassign").Outcome);
        Assert.Equal(CommitOutcome.Rejected, sim.ExecutionCommit("stale-cancel").Outcome);
        Assert.Equal(2, sim.State.Executions.Length);
        Assert.Equal(FleetPhase.Cancelled, sim.State.Executions.Single(item => item.VehicleId == "first-oht").Phase);
        Assert.Equal(FleetPhase.Completed, sim.State.Executions.Single(item => item.VehicleId == "second-oht").Phase);
        var actualOrder = Assert.Single(sim.Orders.Orders);
        Assert.Equal(original.ExecutionId, Assert.Single(actualOrder.RetiredExecutions));
        Assert.Equal(PortA, sim.Ledger.FindCarrier(First)!.Location);
        sim.AssertReplay();
    }

    [Fact]
    public void LoadedCancellationEndsOnlyAfterAConfirmedAlternateDrop()
    {
        var sim = new Fixture(true, [new("oht", "north")]);
        Request(sim, "a", First, StockA, PortA);
        sim.Submit("cancel", McsCommands.Cancel, new TransportInterventionRequest("a", Reason: "Cancel while loaded."), 5);
        sim.Engine.RunUntil(new(5));
        Assert.Equal(TransportOrderStatus.RecoveryRequired, Assert.Single(sim.Orders.Orders).Status);
        Assert.Equal(Slot("oht"), sim.Ledger.FindCarrier(First)!.Location);
        var stale = Assert.Single(sim.Ledger.CarrierReservations).ReservationId;

        sim.Submit("retry-no-target", FleetCommands.Recover, new RecoverFleetTransport("a", Slot("oht"), new(70)), 6);
        sim.Submit("reroute", McsCommands.Redirect, new TransportInterventionRequest("a", Destination: PortB), 7);
        sim.Engine.RunUntil(new(7));
        var reserved = Assert.Single(sim.Ledger.CarrierReservations);
        Assert.NotEqual(stale, reserved.ReservationId);
        Assert.Equal(PortB, reserved.Destination);
        Assert.Equal(CommitOutcome.Rejected, sim.ExecutionCommit("retry-no-target").Outcome);
        Assert.Equal(Slot("oht"), sim.Ledger.FindCarrier(First)!.Location);

        sim.Submit("resume", FleetCommands.Recover, new RecoverFleetTransport("a", Slot("oht"), new(70)), 8);
        sim.Engine.RunUntil(new(80));
        Assert.Equal(PortB, sim.Ledger.FindCarrier(First)!.Location);
        Assert.Empty(sim.Ledger.CarrierReservations);
        Assert.Equal(TransportOrderStatus.Cancelled, Assert.Single(sim.Orders.Orders).Status);
        sim.AssertReplay();
    }

    private static void Request(Fixture sim, string id, CarrierId carrier, CarrierLocation source, CarrierLocation destination) =>
        sim.Submit($"order-{id}", McsCommands.Request, new TransportDemand(id, carrier, source, destination, 0,
            new(100), new(2), new(2), new(5)), 1);

    private static CarrierLocation Slot(string vehicle) => new(CarrierLocationKind.Oht, vehicle, 1);
}
