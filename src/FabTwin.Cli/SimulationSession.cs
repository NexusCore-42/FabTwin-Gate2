using System.Text;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Persistence;
using FabTwin.Simulation;

namespace FabTwin.Cli;

/// <summary>Single-writer local production session. Calls return at committed boundaries.</summary>
public interface IProductionSession : IDisposable
{
    SimulationCheckpoint QueryState();
    CommitRecord? LastCommit { get; }
    JournalPosition Position { get; }
    CommitRecord? RunNext();
    CommitRecord? Advance(SimTime through, bool singleCommit);
    long Submit(CommandEnvelope command);
    void RunUntil(SimTime limit);
    void RunThroughTime(SimTime limit);
    SimulationCheckpoint Save(string path);
    SimulationCheckpoint Resume();
}

public static class ProductionSessions
{
    public static IProductionSession RestoreInteractive(Gate3bScenarioConfiguration scenario, string journalPath, string snapshotPath) =>
        Gate2ScenarioRunner.RestoreInteractive(scenario, journalPath, snapshotPath);

    public static SimulationCheckpoint Inspect(string journal, long sequence, Action<CommitRecord, SimulationState> observe) =>
        Gate2ScenarioRunner.Inspect(journal, sequence, observe);

    public static SimulationCheckpoint ReadRange(SimulationCheckpoint? start, IEnumerable<CommitRecord> records,
        Action<CommitRecord, SimulationState>? observe = null, Func<long,bool>? capture = null,
        Action<SimulationCheckpoint>? onSnapshot = null) =>
        Gate2ScenarioRunner.ReadProductionRange(start, records, observe, capture, onSnapshot);

    public static IProductionSession Create(Gate3bScenarioConfiguration scenario, string journalPath) =>
        Gate2ScenarioRunner.ConnectProduction(scenario, journalPath, null);

    public static IProductionSession Restore(Gate3bScenarioConfiguration scenario, string journalPath, string snapshotPath) =>
        Gate2ScenarioRunner.ConnectProduction(scenario, journalPath, snapshotPath);
}

internal static partial class Gate2ScenarioRunner
{
    internal static IProductionSession RestoreInteractive(Gate3bScenarioConfiguration scenario, string journalPath, string snapshot) =>
        CreateSession(scenario.Logistics.Scenario, ProductionModelVersion, CanonicalJson.Hash(scenario),
            journalPath, scenario.Logistics.Fleet, scenario, snapshot, interactive: true);

    internal static SimulationCheckpoint ReadProductionRange(SimulationCheckpoint? start, IEnumerable<CommitRecord> records,
        Action<CommitRecord, SimulationState>? observe, Func<long,bool>? capture, Action<SimulationCheckpoint>? onSnapshot)
    {
        var (_, reducer, _) = CreateModel(fleetMode: true, productionMode: true);
        return SimulationReplay.Restore(start, records, reducer, observe, capture, onSnapshot);
    }

    internal static SimulationCheckpoint Inspect(string path, long sequence, Action<CommitRecord, SimulationState> observe)
    {
        var journal = JsonlJournal.Read(path);
        if (journal.Manifest.ModelVersion != ProductionModelVersion || sequence < 1 || sequence > journal.Entries.Count)
            throw new ArgumentException("Unknown commit or incompatible model.");
        var (_, reducer, _) = CreateModel(fleetMode: true, productionMode: true);
        return SimulationReplay.Restore(null, journal.Entries.Take(checked((int)sequence)).Select(e => e.Record), reducer, observe);
    }

    internal static IProductionSession ConnectProduction(Gate3bScenarioConfiguration scenario, string journalPath, string? snapshot) =>
        OpenProduction(scenario, journalPath, snapshot);

    private sealed class SimulationSession(SimulationEngine engine, JsonlJournal files, RunDiagnostics diagnostics,
        SimTime horizon) : IProductionSession
    {
        public SimulationEngine Engine => engine;
        public JsonlJournal Journal => files;
        public SimulationCheckpoint QueryState() => engine.GetCheckpoint();
        public CommitRecord? LastCommit => diagnostics.LastCommit;
        public JournalPosition Position => files.Position;
        public CommitRecord? RunNext() => engine.RunNextThrough(horizon);
        public CommitRecord? Advance(SimTime through, bool singleCommit) =>
            engine.RunBoundary(through < horizon ? through : horizon, singleCommit);
        public long Submit(CommandEnvelope command) => engine.Submit(command);
        public void RunUntil(SimTime limit) => PauseAt(limit.Microseconds, false);
        // Unlike PauseAt, record the requested clock even between event boundaries.
        public void RunThroughTime(SimTime limit)
        {
            if (limit > horizon) throw new ArgumentOutOfRangeException(nameof(limit));
            engine.RunUntil(limit);
        }
        public SimulationCheckpoint Resume() => Complete().Checkpoint;

        public void PauseAt(long limit, bool countEvents)
        {
            if (limit < 0 || !countEvents && limit > horizon.Microseconds)
                throw new ArgumentOutOfRangeException(nameof(limit));
            var through = countEvents ? horizon : new SimTime(limit);
            while ((!countEvents || engine.ExecutedEvents < limit) && engine.RunNextThrough(through) is not null)
            {
                // Stop only at execution boundaries, including the last same-time dispatch.
            }
        }

        public SimulationCheckpoint Save(string path)
        {
            var checkpoint = engine.GetCheckpoint();
            new JsonSnapshotStore(path).SaveNew(checkpoint, files.Position);
            return checkpoint;
        }

        public ScenarioRun Complete()
        {
            engine.RunUntil(horizon);
            return new ScenarioRun(engine.GetCheckpoint(), files.Position, diagnostics);
        }

        public void Dispose() => files.Dispose();
    }

    private static SimulationSession OpenProduction(Gate3bScenarioConfiguration scenario, string journalPath, string? snapshot = null) =>
        CreateSession(scenario.Logistics.Scenario, ProductionModelVersion, CanonicalJson.Hash(scenario),
            journalPath, scenario.Logistics.Fleet, scenario, snapshot);

    internal static int PauseProduction(string scenarioPath, string journalPath, string snapshotPath, long limit, bool countEvents)
    {
        if (File.Exists(snapshotPath) || string.Equals(Path.GetFullPath(snapshotPath), Path.GetFullPath(journalPath),
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A new, distinct checkpoint path is required.");
        var scenario = Gate3bScenarioConfiguration.Load(scenarioPath);
        if (limit < 0 || !countEvents && limit > scenario.Logistics.Scenario.UntilMicroseconds)
            throw new ArgumentOutOfRangeException(nameof(limit));
        using var session = OpenProduction(scenario, journalPath);
        session.PauseAt(limit, countEvents);
        var checkpoint = session.Save(snapshotPath);
        Console.WriteLine(Encoding.UTF8.GetString(CanonicalJson.Serialize(new
        {
            status = "paused", checkpoint.CommitSequence, nowMicroseconds = checkpoint.Now.Microseconds,
            session.Engine.ExecutedEvents, pendingCount = checkpoint.Pending.Length,
            checkpointHash = CanonicalJson.Hash(checkpoint), journalHash = session.Journal.Position.Hash
        })));
        return 0;
    }
}
