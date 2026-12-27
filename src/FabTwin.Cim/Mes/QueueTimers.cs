using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Cim.Rtd;

namespace FabTwin.Cim.Mes;

public sealed partial class MesModule
{
    // Equipment owns physical work. MES owns the visit-level intervals derived from it.
    public enum MachineChange { Setup, Process, Pause, Resume, Finish, Abort }

    public static SimulationState ObserveMachine(SimulationState state, MachineChange change, long at,
        EquipmentId equipment, string? operation, string? recipe, string[] wafers)
    {
        if (state.Get(StateKey) is not {} data || !data.TryGetProperty("scheduling",out _)) return state;
        var mes = CanonicalJson.Deserialize<MesState>(data);
        if (mes.Scheduling is not {} plan) return state;
        var visit = mes.Visits.SingleOrDefault(v => v.Equipment == equipment &&
            v.Status is not (VisitState.Completed or VisitState.Cancelled));
        if (visit == null) return state;
        var items = plan.Intervals;
        if (change is MachineChange.Process or MachineChange.Setup)
        {
            items = items.Add(new MachineInterval(operation!, visit.Id, equipment.Value, recipe!,
                change == MachineChange.Setup, at, null, [..wafers]));
        }
        else
        {
            var prior = items.SingleOrDefault(i => i.Visit == visit.Id && i.End == null &&
                (i.Id == operation || change == MachineChange.Abort));
            if (prior == null && change == MachineChange.Abort) return state;
            if (prior == null) throw new InvalidDataException("No open interval for the equipment operation.");
            var paused = prior.PausedUs + (prior.PausedAt is {} since ? at - since : 0);
            items = items.Replace(prior, change switch
            {
                MachineChange.Pause => prior with { PausedAt = at },
                MachineChange.Resume => prior with { PausedAt = null, PausedUs = paused },
                _ => prior with { End = at, PausedAt = null, PausedUs = paused }
            });
        }
        return state.Set(StateKey, Encode(mes with { Scheduling = plan with { Intervals = items } }));
    }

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
        if (lot.CurrentVisitId == id && (lot.Status is LotState.InProduction or LotState.WaitingDispatch ||
            lot is { Status: LotState.Held, BeforeHold: not null } && lot.Reason != "CQT_EXPIRED"))
            Change(draft, HeldFact, lot with { BeforeHold=lot.BeforeHold ?? lot.Status, Status=LotState.Held, Reason="CQT_EXPIRED" });
    }
}
