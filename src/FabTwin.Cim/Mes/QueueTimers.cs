using FabTwin.Contracts;

namespace FabTwin.Cim.Mes;

public sealed partial class MesModule
{
    private const string ScheduleTick = "mes.queue-boundary";
    private static void ArmTimers(MesState state, ProductionLot lot, OperationVisit visit,
        OperationDefinition op, ITransitionDraft draft)
    {
        if (state.Scheduling is not { } plan) return;
        void Wake(string kind, long delay)
        {
            var at = new SimTime(checked(visit.ReadySince.Microseconds + delay));
            draft.ScheduleAt(new($"queue/{kind}/{visit.Id}", ScheduleTick, 1, StateKey, "mes", at,
                EventPhase.Availability, Encode(visit.Id), CorrelationId: visit.Id),at);
        }
        if (plan.Limit(state, visit) is { } q)
        {
            Wake("warning",(q.MaxUs*q.WarningPercent+99)/100);
            Wake("expired",checked(q.MaxUs+1));
        }
        foreach (var wait in plan.Capabilities.Where(c => c.Recipe == op.RecipeId && c.Partial &&
                     c.Minimum > lot.Definition.Wafers.Length).Select(c => c.WaitUs).Distinct().Order())
            Wake($"partial/{wait}",wait);
    }

    private static void CheckDeadline(CommandEnvelope command, MesState state, IReadView view, ITransitionDraft draft)
    {
        if (command.CausationId == null || state.Scheduling is not { } plan) return;
        var id = CanonicalJson.Deserialize<string>(command.Payload);
        var visit = state.Visits.SingleOrDefault(v => v.Id == id);
        if (visit == null || plan.Limit(state,visit) is not { Action: "Hold" } q ||
            view.Now.Microseconds - visit.ReadySince.Microseconds <= q.MaxUs ||
            plan.Intervals.Any(i => i.Visit == id && !i.Setup && i.Start <= visit.ReadySince.Microseconds + q.MaxUs)) return;
        var lot = state.Lots.Single(l => l.Definition.Id == visit.LotId);
        if (lot.CurrentVisitId == id && lot.Status is LotState.InProduction or LotState.WaitingDispatch)
            Change(draft, HeldFact, lot with { BeforeHold=lot.Status, Status=LotState.Held, Reason="CQT_EXPIRED" });
    }
}
