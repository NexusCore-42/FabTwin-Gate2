using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Equipment;

namespace FabTwin.Cli;

// Map committed machine facts to visit-level evidence. Replay never ranks or chooses.
internal static class QueueProjection
{
    public static bool Blocked(IReadView view, string control)
    {
        if (view.Get(MesModule.StateKey) is not { } data || !data.TryGetProperty("scheduling",out _)) return false;
        var state = MesModule.Read(view);
        if (state?.Scheduling is not { } plan) return false;
        var visit = state.Visits.SingleOrDefault(v => v.ControlJobId == control);
        return visit != null && plan.Limit(state,visit) is { Action:"Hold" } limit &&
            view.Now.Microseconds - visit.ReadySince.Microseconds > limit.MaxUs;
    }

    public static SimulationState Observe(Fact fact, SimulationState state)
    {
        if (fact.Type is not (EquipmentFacts.ProcessingStarted or EquipmentFacts.ProcessingCompleted or
            EquipmentFacts.SetupStarted or EquipmentFacts.SetupCompleted or EquipmentFacts.WorkPaused or EquipmentFacts.WorkResumed) ||
            state.Get(MesModule.StateKey) is not { } data || !data.TryGetProperty("scheduling", out _)) return state;
        var mes = CanonicalJson.Deserialize<MesState>(data);
        if (mes.Scheduling is not { } plan) return state;
        var change = CanonicalJson.Deserialize<ChamberChanged>(fact.Payload);
        var start = fact.Type is EquipmentFacts.ProcessingStarted or EquipmentFacts.SetupStarted;
        var work = (change.Chamber.Work ?? change.CompletedWork)!;
        var visit = mes.Visits.SingleOrDefault(v => v.Equipment == change.Equipment &&
            v.Status is not (VisitState.Completed or VisitState.Cancelled));
        if (visit == null) return state;
        var items = plan.Intervals;
        if (start)
            items = items.Add(new MachineInterval(work.OperationId,visit.Id,change.Equipment.Value,work.RecipeId,
                fact.Type == EquipmentFacts.SetupStarted,fact.OccurredAt.Microseconds,null,[..work.Wafers.Select(w => w.Value)]));
        else
        {
            var prior = items.Single(i => i.Id == work.OperationId && i.End == null);
            var at = fact.OccurredAt.Microseconds;
            items = items.Replace(prior,fact.Type switch
            {
                EquipmentFacts.WorkPaused => prior with { PausedAt=at },
                EquipmentFacts.WorkResumed => prior with { PausedAt=null, PausedUs=prior.PausedUs+at-prior.PausedAt!.Value },
                _ => prior with { End=at }
            });
        }
        var next = mes with { Scheduling = plan with { Intervals=items } };
        return state.Set(MesModule.StateKey, CanonicalJson.Deserialize<System.Text.Json.JsonElement>(CanonicalJson.Serialize(next)));
    }
}
