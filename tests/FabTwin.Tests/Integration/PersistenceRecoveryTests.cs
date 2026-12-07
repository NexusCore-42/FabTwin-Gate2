using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Persistence;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class PersistenceRecoveryTests
{
    [Fact]
    public void Read_RejectsATamperedCompleteRecordEvenWithAnIncompleteTail()
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.At("journal.jsonl");
        JournalPosition firstCommit;
        using (var journal = JsonlJournal.Create(path, Manifest()))
        {
            firstCommit = journal.Append(ClockRecord(1));
            journal.Append(ClockRecord(2));
        }

        var rows = File.ReadAllText(path).Split('\n');
        var corrupted = rows[1].Replace(firstCommit.Hash, new string('0', 64), StringComparison.Ordinal);
        Assert.NotEqual(rows[1], corrupted);
        rows[1] = corrupted;
        File.WriteAllText(path, string.Join('\n', rows) + "{\"partial\":");
        var before = File.ReadAllBytes(path);

        Assert.Throws<InvalidDataException>(() => JsonlJournal.Read(path));
        Assert.Throws<InvalidDataException>(() => JsonlJournal.OpenForAppend(path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Journal_RejectsDuplicateAppendAndCompleteMalformedTail()
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.At("journal.jsonl");
        using (var journal = JsonlJournal.Create(path, Manifest()))
        {
            var first = ClockRecord(1);
            var position = journal.Append(first);
            Assert.Throws<InvalidOperationException>(() => journal.Append(first));
            Assert.Equal(position, journal.Position);
        }

        Assert.Single(JsonlJournal.Read(path).Entries);
        File.AppendAllText(path, "{\"partial\":\n");
        Assert.Throws<InvalidDataException>(() => JsonlJournal.Read(path));
    }

    [Fact]
    public void Journal_RequiresACompleteManifest()
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.Write("broken.jsonl", "{\"partial\":");

        Assert.Throws<InvalidDataException>(() => JsonlJournal.Read(path));
        Assert.Throws<InvalidDataException>(() => JsonlJournal.OpenForAppend(path));
    }

    [Fact]
    public void Snapshot_ValidatesPositionAndContentWithoutOverwritingOnInvalidSave()
    {
        using var fixture = new IntegrationFixture();
        var journalFile = fixture.At("journal.jsonl");
        var snapshotFile = fixture.At("checkpoint.json");
        using var journal = JsonlJournal.Create(journalFile, Manifest());
        var checkpoint = SimulationCheckpoint.Empty();
        var snapshot = new JsonSnapshotStore(snapshotFile);

        snapshot.Save(checkpoint, journal.Position);
        var stored = snapshot.Load();
        var file = File.ReadAllBytes(snapshotFile);
        Assert.Equal(journal.Position, stored.Position);
        Assert.Equal(CanonicalJson.Hash(checkpoint), CanonicalJson.Hash(stored.Checkpoint));
        Assert.Throws<ArgumentException>(() => snapshot.Save(checkpoint with { CommitSequence = 1 }, journal.Position));
        Assert.Equal(file, File.ReadAllBytes(snapshotFile));

        var original = File.ReadAllText(snapshotFile);
        var tampered = original.Replace(journal.Position.Hash, new string('0', 64), StringComparison.Ordinal);
        Assert.NotEqual(original, tampered);
        File.WriteAllText(snapshotFile, tampered);
        Assert.Throws<InvalidDataException>(() => snapshot.Load());
    }

    [Fact]
    public void DurableAppendBeforeExposure_RecoversTheFactsAndScheduledFollowUp()
    {
        using var fixture = new IntegrationFixture();
        var recoveredFile = fixture.At("recovered.jsonl");
        var uninterruptedFile = fixture.At("uninterrupted.jsonl");
        var reducer = new SetBySubject();
        var handlers = new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["record"] = new RecordAndFollowUp(),
        };
        var original = InitialCommand();

        using (var durable = JsonlJournal.Create(recoveredFile, Manifest()))
        {
            var interrupted = new SimulationEngine(Manifest(), new InterruptAfterAppendingExecution(durable), handlers, reducer);
            interrupted.Submit(original);
            var before = interrupted.GetCheckpoint();
            var notifications = 0;
            using var subscription = interrupted.Events.Subscribe(_ => notifications++);

            var failure = Record.Exception(() => interrupted.RunNext());

            Assert.NotNull(failure);
            Assert.Contains("Simulated post-append interruption", failure.ToString(), StringComparison.Ordinal);
            Assert.Equal(0, notifications);
            Assert.Equal(CanonicalJson.Hash(before), CanonicalJson.Hash(interrupted.GetCheckpoint()));
            Assert.Equal(before.CommitSequence + 1, durable.Position.CommitSequence);
        }

        var committed = JsonlJournal.Read(recoveredFile);
        var restored = SimulationReplay.Restore(SimulationCheckpoint.Empty(), committed.Entries.Select(row => row.Record), reducer);
        Assert.Equal(7L, restored.Now.Microseconds);
        Assert.Equal("parent", restored.State.Get("parent")?.GetString());
        var followUp = Assert.Single(restored.Pending);
        Assert.Equal("child", followUp.Command.CommandId);
        Assert.Equal(committed.Entries[^1].Record.Trigger!.EventId, followUp.Command.CausationId);

        SimulationCheckpoint recoveredState;
        using (var appending = JsonlJournal.OpenForAppend(recoveredFile))
        {
            var recovered = new SimulationEngine(Manifest(), appending, handlers, reducer, restored);
            recovered.RunUntil(new SimTime(7));
            recoveredState = recovered.GetCheckpoint();
        }
        Assert.Equal("child", recoveredState.State.Get("child")?.GetString());

        SimulationCheckpoint baselineState;
        using (var uninterrupted = JsonlJournal.Create(uninterruptedFile, Manifest()))
        {
            var baseline = new SimulationEngine(Manifest(), uninterrupted, handlers, reducer);
            baseline.Submit(original);
            baseline.RunUntil(new SimTime(7));
            baselineState = baseline.GetCheckpoint();
        }
        Assert.Equal(CanonicalJson.Hash(baselineState), CanonicalJson.Hash(recoveredState));
        Assert.Equal(File.ReadAllBytes(uninterruptedFile), File.ReadAllBytes(recoveredFile));
    }

    private static RunManifest Manifest() => new(
        SimulationEngine.SchemaVersion,
        CanonicalJson.Hash("gate1-recovery"),
        CanonicalJson.Hash(SimulationState.Empty),
        SimulationEngine.KernelVersion,
        SimulationEngine.RandomAlgorithm,
        73,
        SimulationEngine.TimeUnit,
        20,
        8);

    private static CommitRecord ClockRecord(long sequence) => new(
        CommitSequence: sequence,
        BeforeStateVersion: 0,
        StateVersion: 0,
        Kind: CommitKind.Clock,
        Outcome: CommitOutcome.Applied,
        Now: new SimTime(sequence),
        Trigger: null,
        Input: null,
        Reason: null,
        Facts: [],
        Added: [],
        Cancelled: [],
        NextSequence: 1,
        InputCursor: 0,
        LastExecuted: null,
        EventsAtTime: 0,
        RandomChanges: []);

    private static CommandEnvelope InitialCommand() => new(
        "parent", "record", 1, "parent", "scenario", new SimTime(7), EventPhase.Domain,
        JsonSerializer.SerializeToElement("parent"));

    private sealed class RecordAndFollowUp : ICommandHandler
    {
        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
        {
            draft.NextRandom("recovery");
            draft.Publish(new FactDraft("recorded", 1, command.Target, "fixture", command.Payload));
            if (command.CommandId == "parent")
            {
                draft.Schedule(command with
                {
                    CommandId = "child",
                    Target = "child",
                    Payload = JsonSerializer.SerializeToElement("child"),
                });
            }
        }
    }

    private sealed class SetBySubject : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state) => state.Set(fact.Subject, fact.Payload);
    }

    private sealed class InterruptAfterAppendingExecution(JsonlJournal journal) : ICommitJournal
    {
        public JournalPosition Position => journal.Position;

        public JournalPosition Append(CommitRecord record)
        {
            var position = journal.Append(record);
            if (record.Kind == CommitKind.Execution)
            {
                throw new IOException("Simulated post-append interruption.");
            }
            return position;
        }
    }
}
