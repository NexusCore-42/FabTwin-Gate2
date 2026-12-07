using FabTwin.Contracts;

namespace FabTwin.Simulation;

public static class SimulationReplay
{
    public static SimulationCheckpoint Restore(SimulationCheckpoint? checkpoint, IEnumerable<CommitRecord> commits,
        IStateReducer reducer)
    {
        ArgumentNullException.ThrowIfNull(commits);
        ArgumentNullException.ThrowIfNull(reducer);
        var kernel = new KernelState(checkpoint ?? SimulationCheckpoint.Empty());
        foreach (var commit in commits)
            kernel.Apply(commit, kernel.Prepare(commit, reducer, validateRecordedTrigger: true));
        return kernel.Snapshot();
    }
}
