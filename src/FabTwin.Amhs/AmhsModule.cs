using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Amhs;

public sealed class AmhsModule(IMaterialCarrierTransitions material, IE84EquipmentEndpoint equipment)
    : ICommandHandler, IStateReducer
{
    public const string StateKey = "amhs/execution";
    public const string ConfiguredFact = "AmhsConfigured";
    public const string ChangedFact = "AmhsTransportChanged";
    public const string RecoveryRequiredFact = "E84RecoveryRequired";

    public IReadOnlyDictionary<string, ICommandHandler> Handlers =>
        new[] { AmhsCommands.Configure, AmhsCommands.Request, AmhsCommands.Recover, AmhsCommands.Abort,
            AmhsCommands.Advance, AmhsCommands.Timeout }.ToImmutableDictionary(name => name, _ => (ICommandHandler)this,
                StringComparer.Ordinal);

    public static AmhsState? Read(IReadView view) => view.Get(StateKey) is { } json
        ? CanonicalJson.Deserialize<AmhsState>(json) : null;

    public static string? Validate(AmhsDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(definition.VehicleId) || definition.RingNodes.IsDefaultOrEmpty ||
            definition.RingNodes.Length < 2 || definition.RingNodes.Any(string.IsNullOrWhiteSpace) ||
            definition.RingNodes.Distinct(StringComparer.Ordinal).Count() != definition.RingNodes.Length ||
            !definition.RingNodes.Contains(definition.InitialNode) || definition.SegmentDuration.Microseconds == 0 ||
            definition.Endpoints.IsDefaultOrEmpty)
            return "Invalid OHT ring configuration.";

        var locations = new HashSet<CarrierLocation>();
        foreach (var endpoint in definition.Endpoints)
        {
            if (endpoint is null || endpoint.Location is null || !locations.Add(endpoint.Location) ||
                !definition.RingNodes.Contains(endpoint.Node) || endpoint.Location.Kind == CarrierLocationKind.Oht ||
                (endpoint.Location.Kind == CarrierLocationKind.LoadPort) != (endpoint.Port is not null) ||
                endpoint.Port is { } port && (endpoint.Location.Owner != port.Port.Value || endpoint.Location.Slot != 1))
                return "Invalid or duplicate endpoint on the OHT ring.";
        }

        return null;
    }

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        if (command.Type == AmhsCommands.Configure)
        {
            var definition = CanonicalJson.Deserialize<AmhsDefinition>(command.Payload);
            var reason = Read(view) is not null ? "AMHS is already configured." : Validate(definition);
            if (reason is not null)
                draft.Reject(reason);
            else
                Publish(draft, ConfiguredFact, definition);
            return;
        }

        if (Read(view) is not { } state)
        {
            draft.Reject("The AMHS ring is not configured.");
            return;
        }

        switch (command.Type)
        {
            case AmhsCommands.Request:
                Request(state, CanonicalJson.Deserialize<RequestTransport>(command.Payload), view, draft);
                break;
            case AmhsCommands.Recover:
                Recover(state, CanonicalJson.Deserialize<RecoverTransport>(command.Payload), view, draft);
                break;
            case AmhsCommands.Abort:
                var abort = CanonicalJson.Deserialize<AbortTransport>(command.Payload);
                if (state.Active is not { } active || active.Request.TransferId != abort.TransferId ||
                    active.Phase == TransferPhase.RecoveryRequired || string.IsNullOrWhiteSpace(abort.Reason))
                    draft.Reject("No matching active transfer to abort.");
                else
                    Fail(state, active, abort.Reason, false, view, draft);
                break;
            case AmhsCommands.Advance:
            case AmhsCommands.Timeout:
                var timer = CanonicalJson.Deserialize<TransportTimer>(command.Payload);
                if (command.CausationId is null)
                    draft.Reject("Only the simulation may deliver AMHS timers.");
                else if (state.Active is { } work && work.Request.TransferId == timer.Id && work.Attempt == timer.Attempt)
                {
                    if (command.Type == AmhsCommands.Timeout && work.Phase != TransferPhase.RecoveryRequired)
                        Fail(state, work, "E84 simulated timeout.", true, view, draft);
                    else if (command.Type == AmhsCommands.Advance && work.Phase == timer.Phase)
                        Advance(state, work, view, draft);
                }
                break;
            default:
                draft.Reject("Unsupported AMHS command.");
                break;
        }
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (fact.Module != "amhs")
            return state;
        if (fact.Type == ConfiguredFact && state.Get(StateKey) is null)
        {
            var definition = CanonicalJson.Deserialize<AmhsDefinition>(fact.Payload);
            if (Validate(definition) is { } violation)
                throw new InvalidDataException(violation);
            return state.Set(StateKey, Encode(new AmhsState(definition, definition.InitialNode, [])));
        }

        if (fact.Type is not (ChangedFact or RecoveryRequiredFact) || state.Get(StateKey) is not { } value)
            throw new InvalidDataException("Invalid AMHS fact or missing AMHS configuration.");
        var current = CanonicalJson.Deserialize<AmhsState>(value);
        var change = CanonicalJson.Deserialize<TransportChanged>(fact.Payload);
        var previous = current.Executions.SingleOrDefault(item => item.Request.TransferId == change.Execution.Request.TransferId);
        var history = previous is null ? current.Executions.Add(change.Execution) : current.Executions.Replace(previous, change.Execution);
        return state.Set(StateKey, Encode(current with { Executions = history, VehicleNode = change.VehicleNode }));
    }

    private void Request(AmhsState state, RequestTransport request, IReadView view, ITransitionDraft draft)
    {
        var from = FindEndpoint(state, request.Source);
        var to = FindEndpoint(state, request.Destination);
        if (state.Active is not null || string.IsNullOrWhiteSpace(request.TransferId) ||
            state.Executions.Any(item => item.Request.TransferId == request.TransferId) || from is null || to is null ||
            request.Source == request.Destination || (from.Port is null) == (to.Port is null) ||
            request.Timeout.Microseconds == 0)
        {
            draft.Reject("OHT is busy, request ID is used, or the endpoints do not define a valid stocker/buffer to port route.");
            return;
        }

        var work = new TransportExecution(request, CommandId(request.TransferId, 1, "reservation"), 1,
            TransferPhase.AwaitingPickup, from.Port is not null, null, null);
        var reservation = new CarrierReservation(work.ReservationId, request.Carrier, request.Source, state.Oht, request.Destination);
        if (!Accept(draft, material.ReserveCarrier(view, draft, reservation)))
            return;

        Update(draft, work, state.VehicleNode);
        ScheduleAdvance(draft, work, TimeBetween(state, state.VehicleNode, from.Node));
        ScheduleTimeout(draft, work, request.Timeout);
    }

    private void Advance(AmhsState state, TransportExecution work, IReadView view, ITransitionDraft draft)
    {
        var source = FindEndpoint(state, work.Request.Source)!;
        var destination = FindEndpoint(state, work.Request.Destination)!;
        string node = state.VehicleNode;
        switch (work.Phase)
        {
            case TransferPhase.AwaitingPickup:
                if (source.Port is not null && !Port(draft, view, work, source.Port, E84PortAction.Prepare, true))
                    return;
                Next(draft, work, TransferPhase.PickingUp, source.Node, work.Request.PickupDelay);
                break;
            case TransferPhase.PickingUp:
                if (source.Port is not null && !Port(draft, view, work, source.Port, E84PortAction.Transfer, true))
                    return;
                if (!Accept(draft, material.MoveReservedCarrier(view, draft, work.ReservationId, work.Request.Carrier,
                    work.Request.Source, state.Oht)))
                    return;
                if (source.Port is not null)
                    Next(draft, work, TransferPhase.OnVehicleAtSource, node, work.Request.CompletionDelay);
                else
                    Next(draft, work, TransferPhase.Traveling, node, TimeBetween(state, node, destination.Node));
                break;
            case TransferPhase.OnVehicleAtSource:
                if (!Port(draft, view, work, source.Port!, E84PortAction.Complete, true))
                    return;
                Next(draft, work with { PortHeld = false }, TransferPhase.Traveling, node,
                    TimeBetween(state, node, destination.Node));
                break;
            case TransferPhase.Traveling:
                if (destination.Port is not null && !Port(draft, view, work, destination.Port, E84PortAction.Prepare, false))
                    return;
                Next(draft, work with { PortHeld = destination.Port is not null }, TransferPhase.Docking,
                    destination.Node, work.Request.DockDelay);
                break;
            case TransferPhase.Docking:
                if (destination.Port is not null && !Port(draft, view, work, destination.Port, E84PortAction.Transfer, false))
                    return;
                if (!Accept(draft, material.MoveReservedCarrier(view, draft, work.ReservationId, work.Request.Carrier,
                    state.Oht, work.Request.Destination)))
                    return;
                Next(draft, work, TransferPhase.Docked, node, work.Request.CompletionDelay);
                break;
            case TransferPhase.Docked:
                if (destination.Port is not null && !Port(draft, view, work, destination.Port, E84PortAction.Complete, false))
                    return;
                Finish(state, work, view, draft, cancelTimeout: true);
                break;
            default:
                draft.Reject("The transfer cannot advance from this phase.");
                break;
        }
    }

    private void Fail(AmhsState state, TransportExecution work, string reason, bool timeout, IReadView view, ITransitionDraft draft)
    {
        var source = FindEndpoint(state, work.Request.Source)!;
        var port = source.Port ?? FindEndpoint(state, work.Request.Destination)!.Port!;
        bool shouldHold = work.PortHeld || source.Port is null;
        if (shouldHold && !Port(draft, view, work, port, E84PortAction.RequireRecovery, source.Port is not null))
            return;

        // A rejected earlier step consumes its timer, so only cancel when a caller still owns the queued step.
        if (!timeout)
            draft.Cancel(CommandId(work.Request.TransferId, work.Attempt, "timeout"));
        var blocked = work with { Phase = TransferPhase.RecoveryRequired, Failure = reason,
            FailedPhase = work.Phase, PortHeld = shouldHold };
        Publish(draft, RecoveryRequiredFact, new TransportChanged(blocked, state.VehicleNode));
    }

    private void Recover(AmhsState state, RecoverTransport recovery, IReadView view, ITransitionDraft draft)
    {
        if (state.Active is not { Phase: TransferPhase.RecoveryRequired } work || work.Request.TransferId != recovery.TransferId ||
            (!recovery.CancelAtSource && recovery.Timeout.Microseconds == 0) ||
            material.Read(view).FindCarrier(work.Request.Carrier)?.Location != recovery.ConfirmedLocation ||
            recovery.ConfirmedLocation != work.Request.Source && recovery.ConfirmedLocation != state.Oht &&
                recovery.ConfirmedLocation != work.Request.Destination)
        {
            draft.Reject("Explicit recovery must confirm the carrier's actual reserved location.");
            return;
        }

        if (recovery.CancelAtSource && recovery.ConfirmedLocation != work.Request.Source)
        {
            draft.Reject("Cancellation requires the carrier to remain at its original source.");
            return;
        }

        var source = FindEndpoint(state, work.Request.Source)!;
        var destination = FindEndpoint(state, work.Request.Destination)!;
        if (work.PortHeld && !Port(draft, view, work, source.Port ?? destination.Port!, E84PortAction.Recover, source.Port is not null))
            return;
        if (recovery.CancelAtSource)
        {
            if (!Accept(draft, material.ReleaseCarrierReservation(view, draft, work.ReservationId, work.Request.Carrier,
                recovery.ConfirmedLocation)))
                return;

            // Recovery already consumed or cancelled the timeout. Existing advance timers ignore terminal work.
            Update(draft, work with { Phase = TransferPhase.Cancelled, PortHeld = false }, state.VehicleNode);
            return;
        }

        if (recovery.ConfirmedLocation == work.Request.Destination)
        {
            Finish(state, work, view, draft, cancelTimeout: false);
            return;
        }

        bool atSource = recovery.ConfirmedLocation == work.Request.Source;
        var next = work with
        {
            Attempt = checked(work.Attempt + 1), Phase = atSource ? TransferPhase.AwaitingPickup : TransferPhase.Traveling,
            Failure = null, FailedPhase = null, PortHeld = atSource && source.Port is not null
        };
        Update(draft, next, state.VehicleNode);
        ScheduleAdvance(draft, next, TimeBetween(state, state.VehicleNode, atSource ? source.Node : destination.Node));
        ScheduleTimeout(draft, next, recovery.Timeout);
    }

    private void Finish(AmhsState state, TransportExecution work, IReadView view, ITransitionDraft draft, bool cancelTimeout)
    {
        if (!Accept(draft, material.ReleaseCarrierReservation(view, draft, work.ReservationId, work.Request.Carrier,
            work.Request.Destination)))
            return;
        if (cancelTimeout)
            draft.Cancel(CommandId(work.Request.TransferId, work.Attempt, "timeout"));

        Update(draft, work with { Phase = TransferPhase.Completed, PortHeld = false, Failure = null, FailedPhase = null },
            state.VehicleNode);
    }

    private bool Port(ITransitionDraft draft, IReadView view, TransportExecution work, E84PortTarget port,
        E84PortAction action, bool unloading) => Accept(draft, equipment.Stage(view, draft,
            new E84PortUpdate(port, work.ReservationId, work.Request.Carrier, action, unloading)));

    private static bool Accept(ITransitionDraft draft, string? reason)
    {
        if (reason is null)
            return true;
        draft.Reject(reason);
        return false;
    }

    private static void Next(ITransitionDraft draft, TransportExecution work, TransferPhase phase, string node, SimDuration delay)
    {
        work = work with { Phase = phase };
        Update(draft, work, node);
        ScheduleAdvance(draft, work, delay);
    }

    private static void ScheduleAdvance(ITransitionDraft draft, TransportExecution work, SimDuration delay) =>
        Queue(draft, work, AmhsCommands.Advance, work.Phase.ToString(), delay, EventPhase.Completion);

    private static void ScheduleTimeout(ITransitionDraft draft, TransportExecution work, SimDuration delay) =>
        Queue(draft, work, AmhsCommands.Timeout, "timeout", delay, EventPhase.Availability);

    private static void Queue(ITransitionDraft draft, TransportExecution work, string type, string step, SimDuration delay,
        EventPhase phase) => draft.ScheduleAfter(new CommandEnvelope(CommandId(work.Request.TransferId, work.Attempt, step),
            type, 1, StateKey, "amhs", default, phase, Encode(new TransportTimer(work.Request.TransferId, work.Attempt, work.Phase))), delay);

    private static string CommandId(string transferId, long attempt, string step) =>
        FormattableString.Invariant($"amhs/{transferId.Length}/{transferId}/{attempt}/{step}");

    private static TransportEndpoint? FindEndpoint(AmhsState state, CarrierLocation location) =>
        state.Definition.Endpoints.SingleOrDefault(item => item.Location == location);

    private static SimDuration TimeBetween(AmhsState state, string from, string to)
    {
        var ring = state.Definition.RingNodes;
        int steps = (ring.IndexOf(to) - ring.IndexOf(from) + ring.Length) % ring.Length;
        return new SimDuration(checked(steps * state.Definition.SegmentDuration.Microseconds));
    }

    private static void Update(ITransitionDraft draft, TransportExecution work, string node) =>
        Publish(draft, ChangedFact, new TransportChanged(work, node));

    private static void Publish<T>(ITransitionDraft draft, string type, T value) =>
        draft.Publish(new FactDraft(type, 1, StateKey, "amhs", Encode(value)));

    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));

    private sealed record TransportChanged(TransportExecution Execution, string VehicleNode);
    private sealed record TransportTimer(string Id, long Attempt, TransferPhase Phase);
}
