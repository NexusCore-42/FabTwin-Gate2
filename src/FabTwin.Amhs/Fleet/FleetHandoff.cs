using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Amhs;

public sealed partial class FleetModule
{
    public const string HandoffStartedFact = "FleetHandoffStarted";
    public const string PickedUpFact = "FleetCarrierPickedUp";
    public const string DeliveryStartedFact = "FleetDeliveryStarted";
    public const string DeliveredFact = "FleetCarrierDelivered";
    public const string CompletedFact = "FleetTransportCompleted";
    public const string RecoveryRequiredFact = "FleetRecoveryRequired";

    private sealed record EndpointStep(string ExecutionId, long Version, FleetPhase Phase);
    private sealed record DeadlineStep(string ExecutionId, long Attempt);

    private CommandEnvelope? ProposeEndpoint(FleetState state, IReadView view)
    {
        foreach (var execution in state.Executions.Where(item => item.Phase is FleetPhase.ToSource or FleetPhase.ToDestination)
            .OrderByDescending(item => item.Demand.Priority).ThenBy(item => item.AssignedAt)
            .ThenBy(item => item.Id, StringComparer.Ordinal))
        {
            var vehicle = state.Vehicles.Single(item => item.Id == execution.VehicleId);
            var location = execution.Phase == FleetPhase.ToSource ? execution.Demand.Source : Destination(execution);
            if (vehicle.Health == FleetHealth.Available && vehicle.Node == Endpoint(state, location)?.Node && vehicle.Permit is null)
                return InternalCommand(FleetCommands.Reach, execution, new EndpointStep(execution.Id, execution.Version, execution.Phase),
                    view.Now, EventPhase.Domain);
        }
        return null;
    }

    private void ReachEndpoint(FleetState state, EndpointStep step, IReadView view, ITransitionDraft draft)
    {
        if (FindWork(state, step) is not { } work)
            return;
        var vehicle = state.Vehicles.Single(item => item.Id == work.VehicleId);
        bool pickup = work.Phase == FleetPhase.ToSource;
        var endpoint = Endpoint(state, pickup ? work.Demand.Source : Destination(work))!;
        if (vehicle.Health != FleetHealth.Available || vehicle.Node != endpoint.Node || vehicle.Permit is not null ||
            work.Phase is not (FleetPhase.ToSource or FleetPhase.ToDestination))
            return;

        if (endpoint.Port is { } target && Port(draft, view, work, target, E84PortAction.Prepare, pickup) is { } error)
        {
            StopForRecovery(view, draft, work, vehicle, error);
            return;
        }
        var phase = pickup ? FleetPhase.PickingUp : FleetPhase.DroppingOff;
        var changed = work with { Port = endpoint.Port, Unloading = pickup };
        ContinueHandoff(view, draft, changed, vehicle, phase, pickup ? work.Demand.PickupDelay : work.Demand.DockDelay,
            HandoffStartedFact);
    }

    private void FinishHandoff(FleetState state, EndpointStep step, IReadView view, ITransitionDraft draft)
    {
        if (FindWork(state, step) is not { } work || work.PhaseDue != view.Now)
            return;
        var vehicle = state.Vehicles.Single(item => item.Id == work.VehicleId);
        if (vehicle.Health != FleetHealth.Available)
            return;

        switch (work.Phase)
        {
            case FleetPhase.PickingUp:
            case FleetPhase.DroppingOff:
                bool pickup = work.Phase == FleetPhase.PickingUp;
                var from = pickup ? work.Demand.Source : LoadSlot(vehicle.Id);
                var to = pickup ? LoadSlot(vehicle.Id) : Destination(work);
                if (work.Port is { } transferPort &&
                    Port(draft, view, work, transferPort, E84PortAction.Transfer, pickup) is { } transferError)
                {
                    StopForRecovery(view, draft, work, vehicle, transferError);
                    return;
                }
                if (_material.MoveReservedCarrier(view, draft, work.ReservationId, work.Demand.Carrier, from, to) is { } error)
                {
                    draft.Reject(error);
                    return;
                }
                if (pickup && work.Port is null)
                    StartDelivery(view, draft, work, vehicle, PickedUpFact);
                else
                    ContinueHandoff(view, draft, work, vehicle,
                        pickup ? FleetPhase.SourceHandshake : FleetPhase.DestinationHandshake, work.Demand.CompletionDelay,
                        pickup ? PickedUpFact : DeliveredFact);
                return;
            case FleetPhase.SourceHandshake:
            case FleetPhase.DestinationHandshake:
                if (work.Port is { } completePort &&
                    Port(draft, view, work, completePort, E84PortAction.Complete, work.Unloading) is { } completeError)
                {
                    StopForRecovery(view, draft, work, vehicle, completeError);
                    return;
                }
                if (work.Phase == FleetPhase.SourceHandshake)
                    StartDelivery(view, draft, work, vehicle, DeliveryStartedFact);
                else
                    CompleteDelivery(view, draft, work, vehicle);
                return;
        }
    }

    private static FleetExecution? FindWork(FleetState state, EndpointStep step) =>
        state.Executions.SingleOrDefault(item => item.Id == step.ExecutionId && item.Phase == step.Phase && item.Version == step.Version);

    private static CarrierLocation Destination(FleetExecution work) => work.RoutedDestination ?? work.Demand.Destination;

    private void OnDeadline(FleetState state, DeadlineStep deadline, IReadView view, ITransitionDraft draft)
    {
        var work = state.Executions.SingleOrDefault(item => item.Id == deadline.ExecutionId && item.DeadlineAttempt == deadline.Attempt);
        if (work is null || work.Deadline != view.Now || IsTerminal(work.Phase) || work.Phase == FleetPhase.RecoveryRequired)
            return;
        var vehicle = state.Vehicles.Single(item => item.Id == work.VehicleId);
        StopForRecovery(view, draft, work, vehicle, "Transport deadline expired.", timerConsumed: true);
    }

    private void StopForRecovery(IReadView view, ITransitionDraft draft, FleetExecution work, FleetVehicle vehicle,
        string reason, bool timerConsumed = false)
    {
        if (work.Port is { } port && Port(draft, view, work, port, E84PortAction.RequireRecovery, work.Unloading) is { } problem)
        {
            draft.Reject(problem);
            return;
        }
        if (!timerConsumed && work.Deadline is not null)
            draft.Cancel(DeadlineId(work));
        Publish(draft, RecoveryRequiredFact, new FleetChange(
            vehicle with { Motion = FleetMotion.RecoveryRequired, Version = checked(vehicle.Version + 1), WaitingSince = view.Now },
            Execution: work with
            {
                Phase = FleetPhase.RecoveryRequired, ResumePhase = work.Phase, Version = checked(work.Version + 1),
                PhaseDue = null, Deadline = null, Failure = reason,
                RemainingTravel = vehicle.Permit is { } permit ? new(Math.Max(0, permit.Due.Microseconds - view.Now.Microseconds)) : default
            }));
    }

    private string? Port(ITransitionDraft draft, IReadView view, FleetExecution work, E84PortTarget port,
        E84PortAction action, bool unloading) =>
        _equipment.Stage(view, draft, new E84PortUpdate(port, work.ReservationId, work.Demand.Carrier, action, unloading));

    private static void StartDelivery(IReadView view, ITransitionDraft draft, FleetExecution work, FleetVehicle vehicle, string fact) =>
        Publish(draft, fact, new FleetChange(
            vehicle with { Motion = FleetMotion.WaitingForTraffic, WaitingSince = view.Now, Version = checked(vehicle.Version + 1) },
            Execution: work with
            {
                Phase = FleetPhase.ToDestination, Port = null, PhaseDue = null, Version = checked(work.Version + 1)
            }));

    private void CompleteDelivery(IReadView view, ITransitionDraft draft, FleetExecution work, FleetVehicle vehicle)
    {
        if (_material.ReleaseCarrierReservation(view, draft, work.ReservationId, work.Demand.Carrier, Destination(work)) is { } error)
        {
            draft.Reject(error);
            return;
        }
        if (work.Deadline is not null)
            draft.Cancel(DeadlineId(work));
        bool redirectedCancellation = work.CancellationRequested && work.RoutedDestination is not null;
        Publish(draft, redirectedCancellation ? CancelledFact : CompletedFact, new FleetChange(
            vehicle with { Motion = FleetMotion.Idle, WaitingSince = view.Now, ExecutionId = null, Version = checked(vehicle.Version + 1) },
            Execution: work with
            {
                Phase = redirectedCancellation ? FleetPhase.Cancelled : FleetPhase.Completed,
                Port = null, PhaseDue = null, Deadline = null, FinishedAt = view.Now,
                Failure = redirectedCancellation ? "Carrier deposited at the confirmed alternate destination." : null,
                ResumePhase = null, Version = checked(work.Version + 1)
            }));
    }

    private static void ContinueHandoff(IReadView view, ITransitionDraft draft, FleetExecution work, FleetVehicle vehicle,
        FleetPhase phase, SimDuration duration, string fact)
    {
        var next = work with { Phase = phase, Version = checked(work.Version + 1), PhaseDue = view.Now + duration };
        var motion = phase is FleetPhase.PickingUp or FleetPhase.SourceHandshake ? FleetMotion.AtPickup : FleetMotion.AtDelivery;
        Publish(draft, fact, new FleetChange(
            vehicle with { Motion = motion, WaitingSince = view.Now, Version = checked(vehicle.Version + 1) }, Execution: next));
        var timer = InternalCommand(FleetCommands.Handoff, next, new EndpointStep(next.Id, next.Version, next.Phase),
            next.PhaseDue.Value, EventPhase.Completion);
        draft.ScheduleAt(timer, timer.Due);
    }

    private static void ScheduleDeadline(ITransitionDraft draft, FleetExecution work)
    {
        var timer = new CommandEnvelope(DeadlineId(work), FleetCommands.Timeout, 1, StateKey, "amhs-fleet",
            work.Deadline!.Value, EventPhase.Availability, Encode(new DeadlineStep(work.Id, work.DeadlineAttempt)),
            CorrelationId: work.Demand.OrderId);
        draft.ScheduleAt(timer, timer.Due);
    }

    private static string DeadlineId(FleetExecution work) =>
        FormattableString.Invariant($"fleet/deadline/{work.Id}/{work.DeadlineAttempt}");

    private static CommandEnvelope InternalCommand<T>(string type, FleetExecution work, T step, SimTime due, EventPhase phase) =>
        new(FormattableString.Invariant($"{type}/{work.Id}/{work.Version}"), type, 1, StateKey, "amhs-fleet", due, phase,
            Encode(step), CorrelationId: work.Demand.OrderId);
}
