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
        MesModule.MachineChange? signal = fact.Type switch
        {
            EquipmentFacts.ProcessingStarted => MesModule.MachineChange.Process,
            EquipmentFacts.SetupStarted => MesModule.MachineChange.Setup,
            EquipmentFacts.ProcessingCompleted or EquipmentFacts.SetupCompleted => MesModule.MachineChange.Finish,
            EquipmentFacts.WorkPaused => MesModule.MachineChange.Pause,
            EquipmentFacts.WorkResumed => MesModule.MachineChange.Resume,
            "DeviceJobWorkAborted" => MesModule.MachineChange.Abort,
            _ => null
        };
        if (signal == null || state.Get(MesModule.StateKey) is not {} data ||
            !data.TryGetProperty("scheduling",out _)) return state;
        var change = CanonicalJson.Deserialize<ChamberChanged>(fact.Payload);
        var work = change.Chamber.Work ?? change.CompletedWork;
        return MesModule.ObserveMachine(state, signal.Value, fact.OccurredAt.Microseconds, change.Equipment,
            work?.OperationId, work?.RecipeId, work?.Wafers.Select(w => w.Value).ToArray() ?? []);
    }
}
