using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Cim.Mes;

public enum VisitState
{
    Ready, Claimed, AwaitingInbound, Arrived, VerifyingIdentity, VerifyingSlots, EnablingAccess,
    CreatingProcessJob, CreatingControlJob, StartingJob, Processing, RevokingAccess, ReadyToUnload,
    AwaitingOutbound, Completed, Held, Failed, Cancelled
}
public enum TransportPurpose { InitialInbound, InterOperationInbound, StagingReturn, FinalStorage }
public sealed record VisitTransport(string OrderId, TransportPurpose Purpose, CarrierLocation Source, CarrierLocation Destination,
    int Attempt, string? ExecutionId = null, long? OrderVersion = null);

public sealed record OperationVisit(string Id, string LotId, int RouteRevision, string OperationId, int Index, int Attempt,
    SimTime ReadySince, VisitState Status, long Version, EquipmentId? Equipment = null, LoadPortId? Port = null,
    string? InboundOrderId = null, string? OutboundOrderId = null, string? ProcessJobId = null, string? ControlJobId = null,
    string? HostRequestId = null, string? Reason = null, SimTime? StartedAt = null, SimTime? FinishedAt = null,
    long? InboundOrderVersion = null, VisitCompletion? Completion = null)
{
    public ImmutableArray<VisitTransport> TransportHistory { get; init; } = [];
}

public sealed record VisitCompletion(string VisitId, EquipmentId Equipment, CarrierId Carrier, string RecipeId,
    string ProcessJobId, string ControlJobId, string OutboundOrderId, string OutboundExecutionId,
    long ControlJobVersion, long OutboundOrderVersion, CarrierLocation DeliverySlot, ImmutableArray<WaferId> ProcessedWafers,
    ImmutableArray<string> ProcessingRuns);

public sealed partial class MesModule
{
    public const string VisitCreatedFact = "OperationVisitCreated";
    public const string VisitChangedFact = "OperationVisitChanged";
    public const string VisitCompletedFact = "OperationVisitCompleted";
    public const string LotCompletedFact = "LotCompleted";

    public static string VisitIdentity(LotDefinition definition, int index, int attempt) =>
        FormattableString.Invariant($"visit/{definition.Id.Length}/{definition.Id}/{definition.RouteRevision}/{index}/{attempt}");

    public CommandEnvelope? Propose(IReadView view)
    {
        if (Read(view) is not { } state)
            return null;
        if ((ProposeRecovery(state, view) ?? ProposeVisitProgress(state, view)) is { } progress)
            return progress;
        foreach (var lot in state.Lots.OrderBy(item => item.ReleasedAt).ThenBy(item => item.Definition.Id, StringComparer.Ordinal))
        {
            if (NextVisitIndex(state, lot) is not { } index)
                continue;
            var request = new OpenVisitRequest(lot.Definition.Id, lot.Version, index);
            string id = FormattableString.Invariant($"mes-open/{VisitIdentity(lot.Definition, index, 1)}/{lot.Version}");
            return new CommandEnvelope(id, MesCommands.OpenVisit, 1, StateKey, "mes", view.Now, EventPhase.Domain,
                Encode(request), CorrelationId: lot.Definition.Id);
        }
        return ProposeDispatch(state, view);
    }

    private static int? NextVisitIndex(MesState state, ProductionLot lot)
    {
        if (lot.Status == LotState.Released && lot.CurrentVisitId is null)
            return 0;
        if (lot.Status is not (LotState.InProduction or LotState.Held) ||
            lot.CurrentVisitId is not { } current || state.Visits.SingleOrDefault(item => item.Id == current) is not
                { Status: VisitState.Completed } previous)
            return null;
        return previous.Index + 1 < RouteFor(state, lot.Definition)!.Operations.Length ? previous.Index + 1 : null;
    }

    private static void OpenVisit(MesState state, OpenVisitRequest request, IReadView view, ITransitionDraft draft)
    {
        var lot = state.Lots.SingleOrDefault(item => item.Definition.Id == request.LotId);
        if (lot is null || lot.Version != request.LotVersion || NextVisitIndex(state, lot) != request.Index)
            return;
        var route = RouteFor(state, lot.Definition)!;
        var definition = route.Operations[request.Index];
        var visit = new OperationVisit(VisitIdentity(lot.Definition, request.Index, 1), lot.Definition.Id, route.Revision,
            definition.Id, request.Index, 1, view.Now, VisitState.Ready, 1);
        Publish(draft, VisitCreatedFact, visit.Id, visit);
        ArmTimers(state, lot, visit, definition, draft);
    }

    private static MesState ApplyVisit(Fact fact, MesState state)
    {
        var next = CanonicalJson.Deserialize<OperationVisit>(fact.Payload);
        var lot = state.Lots.SingleOrDefault(item => item.Definition.Id == next.LotId)
            ?? throw new InvalidDataException("A visit must belong to an admitted lot.");
        var prior = state.Visits.SingleOrDefault(item => item.Id == next.Id);
        var route = RouteFor(state, lot.Definition)!;
        if (next.Id != fact.Subject || next.RouteRevision != route.Revision || next.Index < 0 || next.Index >= route.Operations.Length ||
            next.OperationId != route.Operations[next.Index].Id || next.Id != VisitIdentity(lot.Definition, next.Index, next.Attempt))
            throw new InvalidDataException("A visit must match its route revision, operation and deterministic ID.");

        if (fact.Type == VisitCreatedFact)
        {
            if (prior is not null || next is not { Version: 1, Status: VisitState.Ready, Attempt: 1 } ||
                next.ReadySince != fact.OccurredAt || NextVisitIndex(state, lot) != next.Index)
                throw new InvalidDataException("A new visit requires the next unvisited operation.");
            bool held = lot.Status == LotState.Held;
            var waiting = lot with
            {
                CurrentVisitId = next.Id, Version = checked(lot.Version + 1),
                Status = held ? LotState.Held : LotState.WaitingDispatch, BeforeHold = held ? LotState.WaitingDispatch : null
            };
            return state with { Visits = state.Visits.Add(next), Lots = state.Lots.Replace(lot, waiting) };
        }

        if (prior is null || lot.CurrentVisitId != prior.Id || next.Version != checked(prior.Version + 1) ||
            next.ReadySince != prior.ReadySince || prior.Equipment is not null && (next.Equipment != prior.Equipment || next.Port != prior.Port) ||
            (prior.InboundOrderId is not null && next.InboundOrderId != prior.InboundOrderId) ||
            (prior.OutboundOrderId is not null && next.OutboundOrderId != prior.OutboundOrderId) ||
            (prior.ProcessJobId is not null && next.ProcessJobId != prior.ProcessJobId) ||
            (prior.ControlJobId is not null && next.ControlJobId != prior.ControlJobId) ||
            !IsVisitTransition(prior.Status, next.Status))
            throw new InvalidDataException("A visit update is stale or has an illegal lifecycle transition.");
        if (next.Status == VisitState.Completed)
        {
            if (fact.Type != VisitCompletedFact || next.Completion is not { } proof || next.FinishedAt != fact.OccurredAt ||
                CompletionError(lot, prior, route.Operations[next.Index], proof) is not null)
                throw new InvalidDataException("Completing a visit requires complete and associated evidence.");
        }
        else if (fact.Type != VisitChangedFact)
            throw new InvalidDataException("Unexpected visit fact for this lifecycle change.");
        if (next.Status == VisitState.Claimed)
        {
            if (lot.Status != LotState.WaitingDispatch || next.Equipment is null || next.Port is null)
                throw new InvalidDataException("Only a released and eligible waiting lot may claim a tool.");
            state = state with { Lots = state.Lots.Replace(lot, lot with
                { Status = LotState.InProduction, Version = checked(lot.Version + 1) }) };
        }
        return state with { Visits = state.Visits.Replace(prior, next) };
    }

    private static bool IsVisitTransition(VisitState before, VisitState after) => (before, after) switch
    {
        (VisitState.Ready, VisitState.Claimed) or (VisitState.Claimed, VisitState.AwaitingInbound) or
        (VisitState.AwaitingInbound, VisitState.Arrived) or (VisitState.Arrived, VisitState.VerifyingIdentity) or
        (VisitState.VerifyingIdentity, VisitState.VerifyingSlots) or (VisitState.VerifyingSlots, VisitState.EnablingAccess) or
        (VisitState.EnablingAccess, VisitState.CreatingProcessJob) or (VisitState.CreatingProcessJob, VisitState.CreatingControlJob) or
        (VisitState.CreatingControlJob, VisitState.StartingJob) or (VisitState.StartingJob, VisitState.Processing) or
        (VisitState.Processing, VisitState.RevokingAccess) or (VisitState.RevokingAccess, VisitState.ReadyToUnload) or
        (VisitState.ReadyToUnload, VisitState.AwaitingOutbound) or (VisitState.AwaitingOutbound, VisitState.Completed) => true,
        (_, VisitState.Held or VisitState.Failed) => before is not (VisitState.Ready or VisitState.Completed or
            VisitState.Held or VisitState.Failed or VisitState.Cancelled),
        _ => false
    };

    public static string? CompletionError(ProductionLot lot, OperationVisit current, OperationDefinition operation, VisitCompletion proof)
    {
        if (current.Status != VisitState.AwaitingOutbound || lot.CurrentVisitId != current.Id || lot.Definition.Id != current.LotId ||
            lot.Status is not (LotState.InProduction or LotState.Held) || current.Equipment is null || proof.VisitId != current.Id ||
            proof.Equipment != current.Equipment || proof.Carrier != lot.Definition.Carrier || proof.RecipeId != operation.RecipeId ||
            current.InboundOrderVersion is not > 0 || string.IsNullOrWhiteSpace(current.ProcessJobId) ||
            string.IsNullOrWhiteSpace(current.ControlJobId) || string.IsNullOrWhiteSpace(current.OutboundOrderId) ||
            proof.ProcessJobId != current.ProcessJobId || proof.ControlJobId != current.ControlJobId ||
            proof.OutboundOrderId != current.OutboundOrderId || string.IsNullOrWhiteSpace(proof.OutboundExecutionId) ||
            proof.DeliverySlot != lot.Home || proof.ControlJobVersion <= 0 || proof.OutboundOrderVersion <= 0)
            return "The completion does not match the current visit, jobs, device, recipe and physical delivery.";
        if (proof.ProcessedWafers.IsDefault || proof.ProcessedWafers.Length != lot.Definition.Wafers.Length ||
            !lot.Definition.Wafers.ToHashSet().SetEquals(proof.ProcessedWafers) ||
            proof.ProcessingRuns.IsDefaultOrEmpty || proof.ProcessingRuns.Any(string.IsNullOrWhiteSpace) ||
            proof.ProcessingRuns.Distinct(StringComparer.Ordinal).Count() != proof.ProcessingRuns.Length)
            return "The visit must have the complete required wafer set and unique actual processing runs.";
        return null;
    }

    private static void Settle(MesState state, ProductionLot lot, OperationVisit visit, VisitCompletion proof, IReadView view, ITransitionDraft draft)
    {
        var route = RouteFor(state, lot.Definition)!;
        if (CompletionError(lot, visit, route.Operations[visit.Index], proof) is { } error)
        {
            draft.Reject(error);
            return;
        }
        Publish(draft, VisitCompletedFact, visit.Id, visit with
        {
            Status = VisitState.Completed, Completion = proof, FinishedAt = view.Now, Version = checked(visit.Version + 1),
        });
        if (lot.Status == LotState.InProduction && visit.Index == route.Operations.Length - 1)
            Change(draft, LotCompletedFact, lot with { Status = LotState.Completed, FinishedAt = view.Now, BeforeHold = null, Reason = null });
    }

    private static void ChangeVisit(ITransitionDraft draft, OperationVisit visit) =>
        Publish(draft, VisitChangedFact, visit.Id, visit with { Version = checked(visit.Version + 1) });
    private sealed record OpenVisitRequest(string LotId, long LotVersion, int Index);
}
