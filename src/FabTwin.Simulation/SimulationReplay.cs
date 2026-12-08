using FabTwin.Contracts;

namespace FabTwin.Simulation;

public static class SimulationReplay
{
    public static SimulationCheckpoint Restore(SimulationCheckpoint? checkpoint, IEnumerable<CommitRecord> commits,
        IStateReducer reducer) => Restore(checkpoint, commits, reducer, null);

    public static SimulationCheckpoint Restore(SimulationCheckpoint? checkpoint, IEnumerable<CommitRecord> commits,
        IStateReducer reducer, Action<CommitRecord, SimulationState>? onApplied)
    {
        ArgumentNullException.ThrowIfNull(commits);
        ArgumentNullException.ThrowIfNull(reducer);
        var kernel = new KernelState(checkpoint ?? SimulationCheckpoint.Empty());
        foreach (var commit in commits)
        {
            var prepared = kernel.Prepare(commit, reducer, validateRecordedTrigger: true);
            kernel.Apply(commit, prepared);
            onApplied?.Invoke(commit, prepared.State);
        }
        return kernel.Snapshot();
    }
}
