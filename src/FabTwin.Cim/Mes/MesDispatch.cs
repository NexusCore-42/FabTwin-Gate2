using FabTwin.Cim.Rtd;
using FabTwin.Contracts;

namespace FabTwin.Cim.Mes;

public sealed partial class MesModule
{
    public const string DispatchDecisionFact = "DispatchDecisionCommitted";
    public const string DispatchWaitingFact = "DispatchWaiting";

    private CommandEnvelope? ProposeDispatch(MesState state, IReadView view)
    {
        if (resources is null)
            return null;
        var evaluation = FifoDispatch.Evaluate(state, material.Read(view), view, resources);
        if (evaluation.Selected is null && evaluation.Candidates.SequenceEqual(state.Waits))
            return null;
        var ticket = new DispatchTicket(view.StateVersion, CanonicalJson.Hash(evaluation));
        return new(FormattableString.Invariant($"mes-dispatch/{view.StateVersion}"), MesCommands.Dispatch, 1, StateKey,
            "rtd", view.Now, EventPhase.Domain, Encode(ticket), CorrelationId: evaluation.Selected?.VisitId);
    }

    private void CommitDispatch(MesState state, DispatchTicket ticket, IReadView view, ITransitionDraft draft)
    {
        if (resources is null || ticket.StateVersion != view.StateVersion)
            return;
        var assessment = FifoDispatch.Evaluate(state, material.Read(view), view, resources);
        if (ticket.Assessment != CanonicalJson.Hash(assessment))
            return;
        if (assessment.Selected is not { } next)
        {
            if (!assessment.Candidates.SequenceEqual(state.Waits))
                Publish(draft, DispatchWaitingFact, StateKey, assessment.Candidates);
            return;
        }

        var visit = state.Visits.Single(item => item.Id == next.VisitId);
        var decision = new DispatchDecision($"dispatch/{visit.Id}", state.Scheduling?.Policy ?? FifoDispatch.Version, FifoDispatch.TieBreak, view.Now,
            assessment.Candidates, next);
        Publish(draft, DispatchDecisionFact, visit.Id, decision);
        ChangeVisit(draft, visit with { Status = VisitState.Claimed, Equipment = next.Equipment, Port = next.Port, StartedAt = view.Now });
    }

    private static MesState ApplyDispatch(Fact fact, MesState state)
    {
        if (fact.Type == DispatchWaitingFact)
            return state with { Waits = CanonicalJson.Deserialize<System.Collections.Immutable.ImmutableArray<DispatchCandidate>>(fact.Payload) };
        var decision = CanonicalJson.Deserialize<DispatchDecision>(fact.Payload);
        if (decision.Selected is not { Rejection: null, Equipment: not null, Port: not null } selected ||
            selected.VisitId != fact.Subject || decision.PolicyVersion != (state.Scheduling?.Policy ?? FifoDispatch.Version) ||
            decision.At != fact.OccurredAt || !decision.Candidates.Contains(selected) ||
            state.Decisions.Any(item => item.Id == decision.Id || item.Selected?.VisitId == selected.VisitId) ||
            !state.Visits.Any(item => item.Id == selected.VisitId && item.Status == VisitState.Ready))
            throw new InvalidDataException("RTD decision is stale or not supported by an eligible candidate.");
        return state with { Decisions = state.Decisions.Add(decision), Waits = [] };
    }

    private sealed record DispatchTicket(long StateVersion, string Assessment);
}
