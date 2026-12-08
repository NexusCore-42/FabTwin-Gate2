using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Cim.Mcs;

public sealed partial class McsModule(ITransportExecutionPort fleet) : ICommandHandler, IStateReducer, IDispatchPlanner
{
    public const string StateKey = "cim/mcs";
    public const string RequestedFact = "McsOrderRequested";
    public const string AcceptedFact = "McsOrderAccepted";
    public const string ProgressedFact = "McsOrderProgressed";
    public const string CancellationRequestedFact = "McsCancellationRequested";
    public const string RedirectRequestedFact = "McsRedirectAccepted";
    public const string ReassignmentRequestedFact = "McsReassignmentAccepted";

    public IReadOnlyDictionary<string, ICommandHandler> Handlers =>
        new[] { McsCommands.Request, McsCommands.Observe, McsCommands.Cancel, McsCommands.Redirect, McsCommands.Reassign }
            .ToImmutableDictionary(type => type, _ => (ICommandHandler)this,
            StringComparer.Ordinal);

    public static McsState Read(IReadView view) => ReadState(view.Get(StateKey));

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var state = Read(view);
        switch (command.Type)
        {
            case McsCommands.Request:
                Request(state, command, CanonicalJson.Deserialize<TransportDemand>(command.Payload), view, draft);
                break;
            case McsCommands.Observe:
                if (command.CausationId is null)
                {
                    draft.Reject("Only the dispatch planner may submit an MCS progress observation.");
                    return;
                }
                Observe(state, CanonicalJson.Deserialize<Observation>(command.Payload), view, draft);
                break;
            case McsCommands.Cancel:
            case McsCommands.Redirect:
            case McsCommands.Reassign:
                Intervene(state, command, CanonicalJson.Deserialize<TransportInterventionRequest>(command.Payload), view, draft);
                break;
            default:
                draft.Reject("Unknown MCS command.");
                break;
        }
    }

    public CommandEnvelope? Propose(IReadView view)
    {
        foreach (var order in Read(view).Orders.Where(item => !item.IsTerminal)
            .OrderBy(item => item.RequestedAt).ThenBy(item => item.OrderId, StringComparer.Ordinal))
        {
            var progress = fleet.ReadProgress(view, order.OrderId);
            if (progress is null || !CanObserve(order, progress))
                continue;
            var id = FormattableString.Invariant($"mcs-observe/{view.StateVersion}/{order.OrderId.Length}/{order.OrderId}");
            return new(id, McsCommands.Observe, 1, StateKey, "mcs", view.Now, EventPhase.Domain,
                Encode(new Observation(order.OrderId, order.Version, progress)), CorrelationId: order.CorrelationId,
                ExpectedVersion: order.Version);
        }
        return null;
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (fact.Module != "mcs")
            return state;

        var mcs = ReadState(state.Get(StateKey));
        var next = CanonicalJson.Deserialize<TransportOrder>(fact.Payload);
        if (next.OrderId != fact.Subject)
            throw new InvalidDataException("An MCS fact targets a different order.");
        var before = mcs.Orders.SingleOrDefault(item => item.OrderId == next.OrderId);
        var valid = fact.Type switch
        {
            RequestedFact => before is null && next.Version == 1 && next.Status == TransportOrderStatus.Requested &&
                next.RequestedAt == fact.OccurredAt && next.LastProgress is null && next.FinishedAt is null &&
                next.RedirectedDestination is null && next.RetiredExecutions.IsEmpty,
            AcceptedFact => before is { Status: TransportOrderStatus.Requested } &&
                SameOrder(next, before with { Status = TransportOrderStatus.Accepted, Version = checked(before.Version + 1) }),
            ProgressedFact => before is not null && next.LastProgress is { } progress &&
                CanObserve(before, progress) && SameOrder(next, WithObservation(before, progress, fact.OccurredAt)),
            CancellationRequestedFact => before is { IsTerminal: false } &&
                SameOrder(next, ChangeStatus(before, TransportOrderStatus.CancelRequested)),
            ReassignmentRequestedFact => before is { IsTerminal: false } &&
                SameOrder(next, ChangeStatus(before, TransportOrderStatus.RecoveryRequired)),
            RedirectRequestedFact => before is { IsTerminal: false } && next.RedirectedDestination is not null &&
                next.RedirectedDestination != before.Destination &&
                SameOrder(next, ChangeStatus(before, TransportOrderStatus.RecoveryRequired) with { RedirectedDestination = next.RedirectedDestination }),
            _ => false
        };
        if (!valid)
            throw new InvalidDataException("An MCS fact violates the order lifecycle.");

        var updated = mcs with { Orders = before is null ? mcs.Orders.Add(next) : mcs.Orders.Replace(before, next) };
        return state.Set(StateKey, Encode(updated));
    }

    private void Request(McsState state, CommandEnvelope command, TransportDemand demand, IReadView view, ITransitionDraft draft)
    {
        if (string.IsNullOrWhiteSpace(demand.OrderId) || state.Orders.Any(item => item.OrderId == demand.OrderId))
        {
            draft.Reject("An MCS order requires a new order ID.");
            return;
        }
        var order = new TransportOrder(demand, view.Now, command.CorrelationId ?? command.CommandId,
            TransportOrderStatus.Requested, 1);
        Publish(draft, RequestedFact, order);
        if (fleet.RequestTransport(demand, view, draft) is { } error)
        {
            draft.Reject(error);
            return;
        }
        Publish(draft, AcceptedFact, order with { Status = TransportOrderStatus.Accepted, Version = 2 });
    }

    private void Observe(McsState state, Observation observation, IReadView view, ITransitionDraft draft)
    {
        var order = state.Orders.SingleOrDefault(item => item.OrderId == observation.OrderId);
        if (order is null || order.Version != observation.OrderVersion ||
            fleet.ReadProgress(view, order.OrderId) is not { } progress || progress != observation.Progress ||
            !CanObserve(order, progress))
            return;

        Publish(draft, ProgressedFact, WithObservation(order, progress, view.Now));
    }

    private void Intervene(McsState state, CommandEnvelope command, TransportInterventionRequest request,
        IReadView view, ITransitionDraft draft)
    {
        var order = state.Orders.SingleOrDefault(item => item.OrderId == request.OrderId);
        if (fleet is not ITransportRecoveryPort port || order is not { IsTerminal: false } ||
            (request.ExpectedVersion ?? command.ExpectedVersion) is { } expected && order.Version != expected ||
            request.ExpectedExecutionId is { } attempt && order.ExecutionId != attempt ||
            fleet.ReadProgress(view, request.OrderId) is not { } current ||
            current.ExecutionId != order.ExecutionId || current.ExecutionVersion != (order.LastProgress?.ExecutionVersion ?? 0))
        {
            draft.Reject("The order or its current execution/version does not match the intervention.");
            return;
        }

        var (kind, fact, status) = command.Type switch
        {
            McsCommands.Cancel => (TransportInterventionKind.Cancel, CancellationRequestedFact, TransportOrderStatus.CancelRequested),
            McsCommands.Redirect => (TransportInterventionKind.Redirect, RedirectRequestedFact, TransportOrderStatus.RecoveryRequired),
            _ => (TransportInterventionKind.Reassign, ReassignmentRequestedFact, TransportOrderStatus.RecoveryRequired)
        };
        if (port.Intervene(new(request.OrderId, current.ExecutionId, current.ExecutionVersion, kind,
                request.Reason, request.Destination), view, draft) is { } error)
        {
            draft.Reject(error);
            return;
        }

        var changed = ChangeStatus(order, status);
        if (kind == TransportInterventionKind.Redirect)
            changed = changed with { RedirectedDestination = request.Destination };
        Publish(draft, fact, changed);
    }

    private static TransportOrder ChangeStatus(TransportOrder order, TransportOrderStatus status) =>
        order with { Status = status, Version = checked(order.Version + 1) };

    private static bool CanObserve(TransportOrder order, TransportProgress progress)
    {
        if (order.IsTerminal || progress.OrderId != order.OrderId || progress == order.LastProgress ||
            progress.Destination != order.Destination ||
            progress.Phase == TransportPhase.Completed && !progress.CustodyConfirmed)
            return false;

        if (progress.ExecutionId is not { Length: > 0 } execution)
            return (progress.Phase == TransportPhase.WaitingForResources ||
                    progress.Phase == TransportPhase.Cancelled && order.Status == TransportOrderStatus.CancelRequested) &&
                progress.ExecutionVersion == 0 &&
                (order.ExecutionId is null || order.Status == TransportOrderStatus.RecoveryRequired);
        if (string.IsNullOrWhiteSpace(progress.ReservationId) || progress.ExecutionVersion <= 0 ||
            order.RetiredExecutions.Contains(execution))
            return false;

        if (order.LastProgress is not { ExecutionId: { } previous } earlier)
            return true;
        if (previous != execution)
            return order.Status == TransportOrderStatus.RecoveryRequired && progress.Phase == TransportPhase.Assigned;
        bool redirected = order.RedirectedDestination == progress.Destination && earlier.Destination != progress.Destination;
        if ((!redirected && progress.ReservationId != earlier.ReservationId) || progress.ExecutionVersion <= earlier.ExecutionVersion)
            return false;
        return earlier.Phase == TransportPhase.RecoveryRequired ||
            progress.Phase is TransportPhase.RecoveryRequired or TransportPhase.CancelRequested or TransportPhase.Cancelled or TransportPhase.Failed ||
            Milestone(progress.Phase) >= Milestone(earlier.Phase);
    }

    private static int Milestone(TransportPhase phase) => phase switch
    {
        TransportPhase.WaitingForResources => 0,
        TransportPhase.Assigned => 1,
        TransportPhase.PickingUp => 2,
        TransportPhase.InTransit => 3,
        TransportPhase.Delivering => 4,
        TransportPhase.Completed => 5,
        _ => -1
    };

    private static TransportOrder WithObservation(TransportOrder order, TransportProgress progress, SimTime now)
    {
        var status = progress.Phase switch
        {
            TransportPhase.WaitingForResources => TransportOrderStatus.WaitingForResources,
            TransportPhase.Assigned => TransportOrderStatus.Assigned,
            TransportPhase.PickingUp => TransportOrderStatus.PickingUp,
            TransportPhase.InTransit => TransportOrderStatus.InTransit,
            TransportPhase.Delivering => TransportOrderStatus.Delivering,
            TransportPhase.Completed => TransportOrderStatus.Completed,
            TransportPhase.Cancelled => TransportOrderStatus.Cancelled,
            TransportPhase.CancelRequested => TransportOrderStatus.CancelRequested,
            TransportPhase.Failed => TransportOrderStatus.Failed,
            TransportPhase.RecoveryRequired => TransportOrderStatus.RecoveryRequired,
            _ => throw new InvalidDataException("Unknown AMHS phase in MCS observation.")
        };
        var updated = order with
        {
            LastProgress = progress,
            Status = status,
            Version = checked(order.Version + 1),
            RetiredExecutions = order.ExecutionId is { } retiring && retiring != progress.ExecutionId
                ? order.RetiredExecutions.Add(retiring) : order.RetiredExecutions
        };
        return updated.IsTerminal ? updated with { FinishedAt = now } : updated;
    }

    private static bool SameOrder(TransportOrder first, TransportOrder second) =>
        first.RetiredExecutions.SequenceEqual(second.RetiredExecutions) &&
        (first with { RetiredExecutions = [] }) == (second with { RetiredExecutions = [] });

    private static McsState ReadState(JsonElement? value) => value is { } json
        ? CanonicalJson.Deserialize<McsState>(json) : McsState.Empty;

    private static void Publish(ITransitionDraft draft, string type, TransportOrder order) =>
        draft.Publish(new(type, 1, order.OrderId, "mcs", Encode(order)));

    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));
    private sealed record Observation(string OrderId, long OrderVersion, TransportProgress Progress);
}
