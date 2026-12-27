using System.Globalization;
using System.Text;
using System.Text.Json;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Persistence;
using FabTwin.Simulation;

namespace FabTwin.Cli;

internal static class Program
{
    private const string Usage = """
        Usage:
          FabTwin.Cli run <scenario.yaml> <journal.jsonl> [--until <microseconds>] [--snapshot <path>] [--telemetry]
          FabTwin.Cli replay <journal.jsonl>
          FabTwin.Cli resume <scenario.yaml> <journal.jsonl> [<checkpoint>] [--until <microseconds>] [--snapshot <path>] [--telemetry]
          FabTwin.Cli verify <scenario.yaml> <journal.jsonl>
          FabTwin.Cli compare <left.jsonl> <right.jsonl>
          FabTwin.Cli gate2-run <scenario.yaml> <journal.jsonl>
          FabTwin.Cli gate2-replay <journal.jsonl>
          FabTwin.Cli gate3a-run <scenario.yaml> <journal.jsonl> [--report-dir <path>]
          FabTwin.Cli gate3a-replay <journal.jsonl> [--report-dir <path>]
          FabTwin.Cli gate3b-run <scenario.yaml> <journal.jsonl> [--report-dir <path>]
          FabTwin.Cli gate3b-inject <scenario.yaml> <journal.jsonl> <rules.json> [--until <us> <snapshot> | --resume <snapshot>]
          FabTwin.Cli gate3b-replay <journal.jsonl> [--report-dir <path>]
          FabTwin.Cli gate3b-pause <scenario.yaml> <journal.jsonl> --until <us> <snapshot>
          FabTwin.Cli gate3b-step <scenario.yaml> <journal.jsonl> --count <n> <snapshot>
          FabTwin.Cli gate3b-resume <scenario.yaml> <journal.jsonl> <snapshot> [--report-dir <path>]
        """;

    public static int Main(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        try
        {
            switch (args)
            {
                case ["run", var scenario, var journal, .. var options]:
                    Run(scenario, journal, Options.Parse(options));
                    return 0;
                case ["replay", var journal]:
                    Replay(journal);
                    return 0;
                case ["resume", var scenario, var journal, .. var resumeArgs]:
                    var hasSnapshot = resumeArgs.Length > 0 && !resumeArgs[0].StartsWith("--", StringComparison.Ordinal);
                    Resume(scenario, journal, hasSnapshot ? resumeArgs[0] : null,
                        Options.Parse(hasSnapshot ? resumeArgs[1..] : resumeArgs));
                    return 0;
                case ["verify", var scenario, var journal]:
                    Verify(scenario, journal);
                    return 0;
                case ["compare", var left, var right]:
                    return Compare(left, right);
                case ["gate2-run", var scenario, var journal]:
                    return Gate2ScenarioRunner.Run(scenario, journal);
                case ["gate2-replay", var journal]:
                    return Gate2ScenarioRunner.Replay(journal);
                case ["gate3a-run", var scenario, var journal, .. var fleetOptions]:
                    return Gate2ScenarioRunner.RunFleet(scenario, journal, fleetOptions);
                case ["gate3a-replay", var journal, .. var replayOptions]:
                    return Gate2ScenarioRunner.ReplayFleet(journal, replayOptions);
                case ["gate3b-run", var scenario, var journal, .. var productionOptions]:
                    return Gate2ScenarioRunner.RunProduction(scenario, journal, productionOptions);
                case ["gate3b-inject", var scenario, var journal, var rules]:
                    return Gate2ScenarioRunner.InjectProduction(scenario, journal, rules);
                case ["gate3b-inject", var scenario, var journal, var rules, "--until", var time, var path]:
                    return Gate2ScenarioRunner.InjectProduction(scenario, journal, rules, path, long.Parse(time, CultureInfo.InvariantCulture));
                case ["gate3b-inject", var scenario, var journal, var rules, "--resume", var path]:
                    return Gate2ScenarioRunner.InjectProduction(scenario, journal, rules, path);
                case ["gate3b-pause", var scenario, var journal, "--until", var time, var path]:
                    return Gate2ScenarioRunner.PauseProduction(scenario, journal, path, long.Parse(time, CultureInfo.InvariantCulture), false);
                case ["gate3b-step", var scenario, var journal, "--count", var count, var path]:
                    return Gate2ScenarioRunner.PauseProduction(scenario, journal, path, long.Parse(count, CultureInfo.InvariantCulture), true);
                case ["gate3b-resume", var scenario, var journal, var snapshot, .. var resumeOptions]:
                    return Gate2ScenarioRunner.RunProduction(scenario, journal, resumeOptions, snapshot);
                case ["gate3b-replay", var journal, .. var productionReplayOptions]:
                    return Gate2ScenarioRunner.ReplayProduction(journal, productionReplayOptions);
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException
            or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or JsonException or OverflowException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static void Run(string scenarioPath, string journalPath, Options options)
    {
        var scenario = ScenarioConfiguration.Load(scenarioPath);
        ValidateSnapshotOutput(options.SnapshotPath, journalPath);
        var manifest = ScenarioModel.Manifest(scenario);
        using var journal = JsonlJournal.Create(journalPath, manifest);
        var model = new ScenarioModel();
        var engine = new SimulationEngine(manifest, journal, model.Handlers, model);
        foreach (var command in scenario.Commands)
            engine.Submit(ScenarioModel.Command(command));
        CompleteRun(engine, journal, scenario, options);
    }

    private static void Replay(string journalPath)
    {
        var journal = JsonlJournal.Read(journalPath);
        if (journal.HasIncompleteTail) throw new InvalidDataException("Replay refused: incomplete tail. Use resume to recover the verified prefix.");
        if (journal.Manifest.SchemaVersion != SimulationEngine.SchemaVersion ||
            journal.Manifest.KernelVersion != SimulationEngine.KernelVersion ||
            journal.Manifest.RandomAlgorithm != SimulationEngine.RandomAlgorithm ||
            journal.Manifest.TimeUnit != SimulationEngine.TimeUnit ||
            journal.Manifest.InitialStateHash != CanonicalJson.Hash(SimulationState.Empty))
            throw new InvalidDataException("The journal manifest is incompatible with the Gate 1 scenario model.");

        var checkpoint = SimulationReplay.Restore(null, journal.Entries.Select(entry => entry.Record), new ScenarioModel());
        WriteSummary(checkpoint, LastPosition(journal));
    }

    private static void Resume(string scenarioPath, string journalPath, string? snapshotPath, Options options)
    {
        var scenario = ScenarioConfiguration.Load(scenarioPath);
        ValidateSnapshotOutput(options.SnapshotPath, journalPath);
        var recovered = ReadForScenario(scenario, journalPath);
        var snapshot = snapshotPath is null ? null : new JsonSnapshotStore(snapshotPath).Load();
        if (snapshot is not null &&
            (snapshot.Position.CommitSequence < 0 || snapshot.Position.CommitSequence > recovered.Entries.Count ||
             snapshot.Position != PositionAt(recovered, snapshot.Position.CommitSequence)))
            throw new InvalidDataException("The snapshot position is absent from the journal's verified prefix.");

        var model = new ScenarioModel();
        var skip = checked((int)(snapshot?.Position.CommitSequence ?? 0));
        var checkpoint = SimulationReplay.Restore(snapshot?.Checkpoint, recovered.Entries
            .Skip(skip).Select(entry => entry.Record), model);
        var until = new SimTime(options.UntilMicroseconds ?? scenario.UntilMicroseconds);
        if (until.Microseconds < checkpoint.Now.Microseconds)
            throw new InvalidDataException("The requested horizon is earlier than the recovered clock.");

        using var journal = JsonlJournal.OpenForAppend(journalPath, LastPosition(recovered));
        var engine = new SimulationEngine(recovered.Manifest, journal, model.Handlers, model, checkpoint);
        var admitted = recovered.Entries.Count(entry => entry.Record.Input is not null);
        foreach (var command in scenario.Commands.Skip(admitted))
            engine.Submit(ScenarioModel.Command(command));
        CompleteRun(engine, journal, scenario, options);
    }

    private static void Verify(string scenarioPath, string journalPath)
    {
        var scenario = ScenarioConfiguration.Load(scenarioPath);
        var source = ReadForScenario(scenario, journalPath);
        if (source.HasIncompleteTail) throw new InvalidDataException("Cannot verify a journal with an incomplete tail.");
        var journal = new VerificationJournal(source);
        var model = new ScenarioModel();
        var engine = new SimulationEngine(source.Manifest, journal, model.Handlers, model);
        while (journal.Index < source.Entries.Count)
        {
            var previousIndex = journal.Index;
            var record = source.Entries[previousIndex].Record;
            switch (record.Kind)
            {
                case CommitKind.Input:
                    engine.Submit(record.Input ?? throw new InvalidDataException("Input commit has no command."));
                    break;
                case CommitKind.Clock:
                    engine.RunUntil(record.Now);
                    break;
                case CommitKind.Execution:
                case CommitKind.Dispatch:
                    engine.RunNext();
                    break;
                default:
                    throw new InvalidDataException($"Unsupported commit kind '{record.Kind}'.");
            }

            if (journal.Index == previousIndex)
                throw new InvalidDataException($"Re-execution stopped before commit {record.CommitSequence}.");
        }

        var restored = SimulationReplay.Restore(null, source.Entries.Select(entry => entry.Record), model);
        var reexecuted = engine.GetCheckpoint();
        if (CanonicalJson.Hash(reexecuted) != CanonicalJson.Hash(restored))
            throw new InvalidDataException("Re-execution and recovery produced different final checkpoints.");
        WriteSummary(reexecuted, journal.Position);
    }

    private static int Compare(string leftPath, string rightPath)
    {
        var left = JsonlJournal.Read(leftPath);
        var right = JsonlJournal.Read(rightPath);
        if (left.HasIncompleteTail || right.HasIncompleteTail)
            throw new InvalidDataException("Cannot compare journals with an incomplete tail.");
        var commonCount = Math.Min(left.Entries.Count, right.Entries.Count);
        long? mismatch = left.ManifestPosition == right.ManifestPosition ? null : 0;
        for (var index = 0; mismatch is null && index < commonCount; index++)
        {
            if (left.Entries[index].Position != right.Entries[index].Position)
                mismatch = (long)index + 1;
        }
        if (mismatch is null && left.Entries.Count != right.Entries.Count)
            mismatch = (long)commonCount + 1;

        WriteJson(new { equal = mismatch is null, firstDifferentCommitSequence = mismatch });
        return mismatch is null ? 0 : 3;
    }

    private static JournalReadResult ReadForScenario(ScenarioConfiguration scenario, string journalPath)
    {
        var journal = JsonlJournal.Read(journalPath);
        if (journal.Manifest != ScenarioModel.Manifest(scenario))
            throw new InvalidDataException("The supplied scenario or kernel version does not match the journal manifest.");

        var index = 0;
        foreach (var entry in journal.Entries)
        {
            if (entry.Record.Input is not { } input)
                continue;
            if (index >= scenario.Commands.Length ||
                CanonicalJson.Hash(input) != CanonicalJson.Hash(ScenarioModel.Command(scenario.Commands[index])))
                throw new InvalidDataException($"Scenario input order or content differs at commit {entry.Record.CommitSequence}.");
            index++;
        }
        return journal;
    }

    private static void CompleteRun(
        SimulationEngine engine, JsonlJournal journal, ScenarioConfiguration scenario, Options options)
    {
        using var observation = options.Telemetry
            ? engine.Events.Subscribe(batch => Console.Error.WriteLine(
                Encoding.UTF8.GetString(CanonicalJson.Serialize(batch))))
            : null;
        engine.RunUntil(new SimTime(options.UntilMicroseconds ?? scenario.UntilMicroseconds));
        var checkpoint = engine.GetCheckpoint();
        if (options.SnapshotPath is not null)
            new JsonSnapshotStore(options.SnapshotPath).SaveNew(checkpoint, journal.Position);
        WriteSummary(checkpoint, journal.Position);
    }

    private static void ValidateSnapshotOutput(string? snapshotPath, string journalPath)
    {
        if (snapshotPath is null)
            return;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Path.GetFullPath(snapshotPath).Equals(Path.GetFullPath(journalPath), comparison) ||
            File.Exists(snapshotPath) || Directory.Exists(snapshotPath))
            throw new IOException("The snapshot output must be a new path distinct from the journal.");
    }

    private static JournalPosition LastPosition(JournalReadResult journal) => PositionAt(journal, journal.Entries.Count);

    private static JournalPosition PositionAt(JournalReadResult journal, long sequence) =>
        sequence == 0 ? journal.ManifestPosition : journal.Entries[checked((int)(sequence - 1))].Position;

    private static void WriteSummary(SimulationCheckpoint checkpoint, JournalPosition position) => WriteJson(new
    {
        commitSequence = checkpoint.CommitSequence,
        nowMicroseconds = checkpoint.Now.Microseconds,
        stateHash = CanonicalJson.Hash(checkpoint.State),
        checkpointHash = CanonicalJson.Hash(checkpoint),
        journalHash = position.Hash,
        pendingCount = checkpoint.Pending.Length,
    });

    private static void WriteJson<T>(T value) => Console.WriteLine(Encoding.UTF8.GetString(CanonicalJson.Serialize(value)));

    private sealed record Options(long? UntilMicroseconds, string? SnapshotPath, bool Telemetry)
    {
        internal static Options Parse(string[] args)
        {
            long? until = null;
            string? snapshot = null;
            var telemetry = false;
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--until" when until is null && i + 1 < args.Length:
                        if (!long.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                            throw new FormatException("--until must be a nonnegative time in microseconds.");
                        until = value;
                        break;
                    case "--snapshot" when snapshot is null && i + 1 < args.Length &&
                        !args[i + 1].StartsWith("--", StringComparison.Ordinal):
                        snapshot = args[++i];
                        break;
                    case "--telemetry" when !telemetry:
                        telemetry = true;
                        break;
                    default:
                        throw new FormatException($"Invalid, repeated or incomplete option '{args[i]}'.");
                }
            }
            return new Options(until, snapshot, telemetry);
        }
    }

    private sealed class VerificationJournal(JournalReadResult source) : ICommitJournal
    {
        public JournalPosition Position => PositionAt(source, Index);
        internal int Index { get; private set; }

        public JournalPosition Append(CommitRecord record)
        {
            if (Index >= source.Entries.Count ||
                CanonicalJson.Hash(source.Entries[Index].Record) != CanonicalJson.Hash(record))
                throw new InvalidDataException($"Re-execution first differs at commit {record.CommitSequence}.");
            return source.Entries[Index++].Position;
        }
    }
}
