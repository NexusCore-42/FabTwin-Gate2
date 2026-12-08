using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Amhs;

public sealed partial class FleetModule
{
    public const string CancelRequestedFact = "FleetCancellationRequested";
    public const string CancelledFact = "FleetTransportCancelled";
    public const string ReassignedFact = "FleetTransportRequeued";
    public const string RedirectedFact = "FleetTransportRedirected";
    public const string ResumedFact = "FleetTransportResumed";

    public string? Intervene(TransportIntervention change, IReadView view, ITransitionDraft draft)
    {
        if (Read(view) is not { } state ||
            state.Requests.SingleOrDefault(item => item.Demand.OrderId == change.OrderId) is not { } request ||
            request.Cancelled || request.ExecutionId != change.ExecutionId)
            return "No matching active order/execution for the intervention.";
        if (request.ExecutionId is null)
        {
            if (change.Kind != TransportInterventionKind.Cancel || change.ExecutionVersion != 0)
                return "Only the current cancellation is allowed before assignment.";
            Publish(draft, CancelledFact, new FleetChange(Request: request with { Cancelled = true }));
            return null;
        }

        var work = state.Executions.Single(item => item.Id == request.ExecutionId);
        if (work.Version != change.ExecutionVersion || IsTerminal(work.Phase))
            return "The execution version is stale or transport is terminal.";
        var vehicle = state.Vehicles.Single(item => item.Id == work.VehicleId);
        var carrier = _material.Read(view).FindCarrier(work.Demand.Carrier);
        if (carrier is null)
            return "Cannot confirm the carrier's custody.";

        return change.Kind switch
        {
            TransportInterventionKind.Cancel => RequestCancellation(request, work, vehicle, carrier, change.Reason, view, draft),
            TransportInterventionKind.Redirect => Redirect(state, work, carrier, change.Destination, view, draft),
            TransportInterventionKind.Reassign => Reassign(request, work, vehicle, carrier, change.Reason, view, draft),
            _ => "Unknown transport intervention."
        };
    }

    private string? RequestCancellation(FleetRequest request, FleetExecution work, FleetVehicle vehicle,
        CarrierRecord carrier, string? reason, IReadView view, ITransitionDraft draft)
    {
        if (work.CancellationRequested || carrier.Location == Destination(work))
            return "The transport is already cancelling or the carrier is already delivered.";
        bool atSource = carrier.Location == work.Demand.Source;
        var marked = work with { CancellationRequested = true, Failure = reason ?? "Cancellation requested." };
        if (atSource && vehicle.Permit is null && (work.Port is null || work.Phase == FleetPhase.RecoveryRequired))
            return EndAtSource(request, marked, vehicle, view, draft, reassign: false);
        if (work.Phase == FleetPhase.RecoveryRequired)
        {
            Publish(draft, CancelRequestedFact, new FleetChange(Execution: marked with { Version = checked(work.Version + 1) }));
            return null;
        }
        if (!atSource || work.Port is not null)
        {
            StopForRecovery(view, draft, marked, vehicle, marked.Failure!);
            return null;
        }

        // An empty vehicle already on a segment must reach a safe node before its lease can be released.
        // Retain the execution version used by that one in-flight arrival timer.
        Publish(draft, CancelRequestedFact, new FleetChange(Execution: marked));
        return null;
    }

    private string? Reassign(FleetRequest request, FleetExecution work, FleetVehicle vehicle, CarrierRecord carrier,
        string? reason, IReadView view, ITransitionDraft draft)
    {
        if (carrier.Location != work.Demand.Source || vehicle.Permit is not null ||
            work.Port is not null && work.Phase != FleetPhase.RecoveryRequired)
            return "Reassignment requires confirmed source custody and a safely stopped vehicle/port.";
        return EndAtSource(request, work with { Failure = reason ?? "Vehicle reassigned." }, vehicle, view, draft, reassign: true);
    }

    private string? EndAtSource(FleetRequest request, FleetExecution work, FleetVehicle vehicle, IReadView view,
        ITransitionDraft draft, bool reassign)
    {
        if (work.Port is { } port && Port(draft, view, work, port, E84PortAction.Recover, work.Unloading) is { } portError)
            return portError;
        if (_material.ReleaseCarrierReservation(view, draft, work.ReservationId, work.Demand.Carrier, work.Demand.Source) is { } error)
            return error;
        if (work.Deadline is not null)
            draft.Cancel(DeadlineId(work));
        var nextRequest = reassign
            ? request with
            {
                Demand = request.Demand with { Destination = Destination(work) }, ExecutionId = null,
                Attempt = checked(request.Attempt + 1), ExcludedVehicle = vehicle.Id
            }
            : request;
        Publish(draft, reassign ? ReassignedFact : CancelledFact, new FleetChange(
            vehicle with { Motion = FleetMotion.Idle, ExecutionId = null, Version = checked(vehicle.Version + 1), WaitingSince = view.Now },
            nextRequest, work with
            {
                Phase = FleetPhase.Cancelled, Port = null, PhaseDue = null, Deadline = null,
                FinishedAt = view.Now, ResumePhase = null, Version = checked(work.Version + 1)
            }));
        return null;
    }

    private CommandEnvelope? ProposeCancellation(FleetState state, IReadView view)
    {
        var ledger = _material.Read(view);
        foreach (var item in state.Executions.Where(work => work.CancellationRequested && work.Phase == FleetPhase.ToSource &&
            work.Port is null && ledger.FindCarrier(work.Demand.Carrier)?.Location == work.Demand.Source))
        {
            var vehicle = state.Vehicles.Single(entry => entry.Id == item.VehicleId);
            if (vehicle.Node is not null && vehicle.Permit is null)
                return InternalCommand(FleetCommands.CancelAtNode, item, new EndpointStep(item.Id, item.Version, item.Phase),
                    view.Now, EventPhase.Domain);
        }
        return null;
    }

    private void CancelAtNode(FleetState state, EndpointStep step, IReadView view, ITransitionDraft draft)
    {
        if (FindWork(state, step) is not { CancellationRequested: true, Port: null, Phase: FleetPhase.ToSource } work)
            return;
        var vehicle = state.Vehicles.Single(item => item.Id == work.VehicleId);
        var request = state.Requests.Single(item => item.ExecutionId == work.Id);
        if (vehicle.Node is not null && vehicle.Permit is null &&
            _material.Read(view).FindCarrier(work.Demand.Carrier)?.Location == work.Demand.Source &&
            EndAtSource(request, work, vehicle, view, draft, reassign: false) is { } reason)
            draft.Reject(reason);
    }

    private string? Redirect(FleetState state, FleetExecution work, CarrierRecord carrier, CarrierLocation? destination,
        IReadView view, ITransitionDraft draft)
    {
        if (work.Phase != FleetPhase.RecoveryRequired || destination is null || Endpoint(state, destination) is null ||
            state.UnavailableEndpoints.Contains(destination))
            return "Redirect requires a recoverable order and an available configured alternate destination.";
        var old = _material.Read(view).CarrierReservations.SingleOrDefault(item => item.ReservationId == work.ReservationId);
        if (old?.Stamp is not { } stamp)
            return "The current custody reservation is missing.";
        if (work.Port is { } port && Port(draft, view, work, port, E84PortAction.Recover, work.Unloading) is { } portError)
            return portError;

        var nextStamp = stamp with { Version = checked(stamp.Version + 1), AcquiredAt = view.Now };
        var token = FormattableString.Invariant($"fleet/{work.Id}/custody/{nextStamp.Version}");
        var replacement = old with { ReservationId = token, Destination = destination, Stamp = nextStamp };
        if (_material.RetargetCarrier(view, draft, new(old.ReservationId, stamp.Version, carrier.Version, carrier.Location, replacement)) is { } error)
            return error;
        Publish(draft, RedirectedFact, new FleetChange(Execution: work with
        {
            ReservationId = token, RoutedDestination = destination, Port = null, Version = checked(work.Version + 1)
        }));
        return null;
    }

    private void Recover(FleetState state, RecoverFleetTransport command, IReadView view, ITransitionDraft draft)
    {
        var request = state.Requests.SingleOrDefault(item => item.Demand.OrderId == command.OrderId);
        var work = request?.ExecutionId is { } id ? state.Executions.Single(item => item.Id == id) : null;
        if (work is not { Phase: FleetPhase.RecoveryRequired } || command.Timeout.Microseconds == 0 ||
            command.ExpectedExecutionVersion is { } expected && work.Version != expected ||
            _material.Read(view).FindCarrier(work.Demand.Carrier)?.Location != command.ConfirmedLocation ||
            command.ConfirmedLocation is null)
        {
            draft.Reject("Recovery must identify the current execution and confirmed carrier custody.");
            return;
        }
        var vehicle = state.Vehicles.Single(item => item.Id == work.VehicleId);
        bool atSource = command.ConfirmedLocation == work.Demand.Source;
        bool atDestination = command.ConfirmedLocation == Destination(work);
        if (work.CancellationRequested && atSource && vehicle.Permit is null)
        {
            if (EndAtSource(request!, work, vehicle, view, draft, reassign: false) is { } cancelError)
                draft.Reject(cancelError);
            return;
        }
        if (!atDestination && (vehicle.Health != FleetHealth.Available ||
            (!atSource && command.ConfirmedLocation != LoadSlot(vehicle.Id)) ||
            (work.CancellationRequested && !atSource && work.RoutedDestination is null) ||
            (atSource && !work.CancellationRequested && state.UnavailableEndpoints.Contains(work.Demand.Source)) ||
            (!work.CancellationRequested && state.UnavailableEndpoints.Contains(Destination(work))) ||
            (work.RoutedDestination is not null && state.UnavailableEndpoints.Contains(Destination(work)))))
        {
            draft.Reject("Recovery requires an available vehicle/path or a confirmed safe alternate destination.");
            return;
        }
        if (work.Port is { } port && Port(draft, view, work, port, E84PortAction.Recover, work.Unloading) is { } portError)
        {
            draft.Reject(portError);
            return;
        }
        if (atDestination)
        {
            CompleteDelivery(view, draft, work, vehicle);
            return;
        }
        var resumed = work with
        {
            Phase = atSource ? FleetPhase.ToSource : FleetPhase.ToDestination, PhaseDue = null, ResumePhase = null, Port = null,
            Failure = null, Deadline = view.Now + command.Timeout, DeadlineAttempt = checked(work.DeadlineAttempt + 1),
            Version = checked(work.Version + 1), RemainingTravel = default
        };
        var moving = vehicle with
        {
            Motion = vehicle.Permit is null ? FleetMotion.WaitingForTraffic : FleetMotion.Moving,
            WaitingSince = view.Now, Version = checked(vehicle.Version + 1),
            Permit = vehicle.Permit is { } permit ? permit with { Due = view.Now + work.RemainingTravel } : null
        };
        Publish(draft, ResumedFact, new FleetChange(moving, Execution: resumed));
        ScheduleDeadline(draft, resumed);
        if (moving.Permit is not null)
            ScheduleArrival(draft, moving, resumed);
    }
}
