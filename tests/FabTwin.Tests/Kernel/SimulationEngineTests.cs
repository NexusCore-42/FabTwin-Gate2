using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Kernel;

public sealed class SimulationEngineTests
{
    [Fact]
    public void ClockExecutesByTimestampRoundPhaseAndSequence()
    {
        var observed = new List<(string Id, long Time)>();
        var (engine, journal) = Create((command, view, draft) =>
        {
            Assert.Equal(command.Due, view.Now);
            if (command.CommandId == "completion")
                draft.ScheduleAfter(Command("child", phase: EventPhase.Completion), default);
            draft.Publish(FactFor(command.CommandId));
        });
        using var subscription = engine.Events.Subscribe(batch =>
            observed.AddRange(batch.Facts.Select(fact => (fact.Subject, fact.OccurredAt.Microseconds))));

        engine.Submit(Command("late", 15));
        engine.Submit(Command("domain-first", 10));
        engine.Submit(Command("early", 4));
        engine.Submit(Command("completion", 10, EventPhase.Completion));
        engine.Submit(Command("availability", 10, EventPhase.Availability));
        engine.Submit(Command("domain-last", 10));

        engine.RunUntil(new(10));
        Assert.Equal(new[] { ("early", 4L), ("completion", 10L), ("availability", 10L), ("domain-first", 10L),
            ("domain-last", 10L), ("child", 10L) }, observed);
        Assert.Equal(10, engine.Now.Microseconds);
        Assert.Equal("late", Assert.Single(engine.GetCheckpoint().Pending).Command.CommandId);
        var child = journal.Records.Single(record => record.Trigger?.Command.CommandId == "child");
        var parent = journal.Records.Single(record => record.Trigger?.Command.CommandId == "completion");
        Assert.Equal(1, child.Trigger!.Key.Delta);
        Assert.Equal(parent.Trigger!.EventId, child.Trigger.Command.CausationId);

        Assert.Equal("late", engine.RunNext()!.Trigger!.Command.CommandId);
        Assert.Null(engine.RunNext());
        Assert.Equal(15, engine.Now.Microseconds);
    }

    [Fact]
    public void RunUntilAuditsIdleTimeWithoutRemovingTheNextFutureEvent()
    {
        var (engine, journal) = Create((_, _, _) => throw new InvalidOperationException());
        engine.Submit(Command("future", 9));
        engine.RunUntil(new(5));
        engine.RunUntil(new(5));

        Assert.Equal(5, engine.Now.Microseconds);
        var idle = Assert.Single(journal.Records, r => r.Kind == CommitKind.Clock);
        Assert.Empty(idle.Facts);
        Assert.Equal("future", Assert.Single(engine.GetCheckpoint().Pending).Command.CommandId);
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.RunUntil(new(4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Submit(Command("past", 4)));
        Assert.Equal(5, SimulationReplay.Restore(null, journal.Records, new RecordingReducer()).Now.Microseconds);
    }

    [Fact]
    public void InputInAnAlreadyProcessedTickEntersTheNextRound()
    {
        var (engine, _) = Create((command, _, draft) => draft.Publish(FactFor(command.CommandId)));
        engine.Submit(Command("first", 8));
        engine.Submit(Command("remaining", 8));
        Assert.Equal("first", engine.RunNext()!.Trigger!.Command.CommandId);
        engine.Submit(Command("late-arrival", 8, EventPhase.Completion));

        Assert.Equal("remaining", engine.RunNext()!.Trigger!.Command.CommandId);
        Assert.Equal(1, engine.RunNext()!.Trigger!.Key.Delta);
    }

    [Fact]
    public void FactsArePublishedAfterTheFullCommitAndCannotReenterTheEngine()
    {
        var notifications = new List<string>();
        var errors = new List<Exception>();
        SimulationEngine? engine = null;
        (var simulation, var journal) = Create((command, _, draft) =>
        {
            engine!.Events.Publish(FactFor(command.CommandId));
            if (command.CommandId == "A")
            {
                draft.Publish(FactFor("A-second"));
                draft.Schedule(Command("B", 1));
                Assert.Empty(notifications);
            }
        }, observerError: errors.Add);
        engine = simulation;

        using var first = engine.Events.Subscribe(batch =>
        {
            notifications.Add($"first:{batch.Facts[0].Subject}");
            Assert.Equal(batch.CommitSequence, journal.Position.CommitSequence);
            Assert.Equal(batch.CommitSequence, engine.GetCheckpoint().CommitSequence);
            if (batch.Facts[0].Subject == "A")
            {
                Assert.Equal(2, batch.Facts.Length);
                Assert.Equal("A-second", batch.State.Get("A-second")!.Value.GetString());
                Assert.Throws<InvalidOperationException>(() => engine.RunNext());
                Assert.Throws<InvalidOperationException>(() => engine.Submit(Command("illegal", 1)));
                Assert.Throws<InvalidOperationException>(() => engine.Events.Publish(FactFor("illegal")));
                throw new InvalidOperationException("observer failure");
            }
        });
        using var second = engine.Events.Subscribe(batch => notifications.Add($"second:{batch.Facts[0].Subject}"));
        engine.Submit(Command("A", 1));
        engine.RunUntil(new(1));

        Assert.Equal(new[] { "first:A", "second:A", "first:B", "second:B" }, notifications);
        Assert.Equal("observer failure", Assert.Single(errors).Message);
        var firstRun = journal.Records.First(r => r.Kind == CommitKind.Execution);
        Assert.Equal(new FactId(firstRun.CommitSequence, 1), firstRun.Facts[1].Id);
        Assert.Equal("A", journal.Records.Last().Facts[0].CorrelationId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailureBeforeDurabilityDoesNotExposeMutation(bool failInReducer)
    {
        var reducer = new RecordingReducer(failInReducer ? "broken" : null);
        var (engine, journal) = Create((_, _, draft) =>
        {
            draft.Publish(FactFor("first"));
            _ = draft.NextRandom("domain/unit/test");
            draft.Schedule(Command("future", 3));
            draft.Cancel("victim");
            if (failInReducer)
                draft.Publish(FactFor("broken"));
            else
                throw new InvalidOperationException("planner failed");
        }, reducer);
        var observed = new List<FactBatch>();
        using var subscription = engine.Events.Subscribe(observed.Add);
        engine.Submit(Command("trigger", 1));
        engine.Submit(Command("victim", 2));
        string baseline = CanonicalJson.Hash(engine.GetCheckpoint());

        Assert.Throws<InvalidOperationException>(() => engine.RunNext());

        Assert.True(engine.IsFaulted);
        Assert.Equal(2, journal.Position.CommitSequence);
        Assert.Equal(baseline, CanonicalJson.Hash(engine.GetCheckpoint()));
        Assert.Empty(observed);
        Assert.Throws<InvalidOperationException>(() => engine.RunNext());
    }

    [Fact]
    public void RejectionConsumesOnlyTheCommandAndDuplicateIngressIsAudited()
    {
        var (engine, journal) = Create((_, _, draft) =>
        {
            draft.Publish(FactFor("discard"));
            _ = draft.NextRandom("discard");
            draft.Schedule(Command("discard", 3));
            draft.Reject("test rejection");
        });
        var submitted = Command("once", 2);
        long sequence = engine.Submit(submitted);
        Assert.Equal(CommitOutcome.Rejected, engine.RunNext()!.Outcome);
        engine.RunUntil(new(3));
        Assert.Equal(sequence, engine.Submit(submitted));
        Assert.Equal(CommitOutcome.Duplicate, journal.Records.Last().Outcome);
        Assert.Throws<ArgumentException>(() => engine.Submit(submitted with { Target = "different" }));
        var state = engine.GetCheckpoint();
        Assert.Equal(2, state.InputCursor);
        Assert.Empty(state.Pending);
        Assert.Empty(state.State.Values);
        Assert.Empty(state.RandomStates);
        Assert.Equal(CanonicalJson.Hash(state),
            CanonicalJson.Hash(SimulationReplay.Restore(null, journal.Records, new RecordingReducer())));
    }

    [Fact]
    public void CancellationDoesNotAdvanceTheClockOrLeaveLiveWorkOnReplay()
    {
        var (engine, journal) = Create((_, _, draft) => draft.Cancel("timer"));
        engine.Submit(Command("timer", 100));
        engine.Submit(Command("cancel", 4));
        Assert.Equal("timer", Assert.Single(engine.RunNext()!.Cancelled));
        Assert.Null(engine.RunNext());
        Assert.Equal(4, engine.Now.Microseconds);
        Assert.Empty(SimulationReplay.Restore(null, journal.Records, new RecordingReducer()).Pending);
    }

    [Fact]
    public void ZeroDelayLoopStopsAtTheLastCommittedBoundaryWithCausation()
    {
        var (engine, journal) = Create((command, _, draft) =>
            draft.Schedule(Command(command.CommandId + "x", command.Due.Microseconds)), maxDelta: 2);
        engine.Submit(Command("start", 1));

        var error = Assert.Throws<SimulationLimitException>(() => engine.RunUntil(new(5)));

        Assert.Equal(3, error.Command.Key.Delta);
        Assert.Contains("event:1", error.Message);
        Assert.Equal(4, journal.Position.CommitSequence);
        Assert.Equal(error.Command.Key, Assert.Single(engine.GetCheckpoint().Pending).Key);
    }

    [Fact]
    public void EventBudgetAlsoGuardsLargeSingleRounds()
    {
        var (engine, journal) = Create((_, _, _) => { }, maxEvents: 2);
        engine.Submit(Command("first", 1));
        engine.Submit(Command("second", 1));
        engine.Submit(Command("third", 1));

        Assert.Throws<SimulationLimitException>(() => engine.RunUntil(new(1)));
        Assert.Equal(5, journal.Position.CommitSequence);
        Assert.Equal("third", Assert.Single(engine.GetCheckpoint().Pending).Command.CommandId);
    }

    [Fact]
    public void DispatchWaitsForSameTimeDescendantsAndThenRecordsItsDecision()
    {
        var (engine, journal) = Create((command, _, draft) =>
        {
            draft.Publish(FactFor(command.CommandId));
            if (command.CommandId == "arrival")
                draft.Schedule(Command("qualification", 4));
        }, dispatchPlanner: new TestDispatcher());
        engine.Submit(Command("arrival", 4, EventPhase.Completion));
        engine.Submit(Command("available", 4, EventPhase.Availability));

        engine.RunUntil(new(4));

        Assert.Equal(new[] { "arrival", "available", "qualification", "dispatch" }, journal.Records
            .Where(record => record.Kind == CommitKind.Execution).Select(record => record.Trigger!.Command.CommandId));
        var decision = Assert.Single(journal.Records, record => record.Kind == CommitKind.Dispatch);
        Assert.Equal(2, Assert.Single(decision.Added).Key.Delta);
        Assert.NotNull(engine.GetCheckpoint().State.Get("dispatch"));
    }

    [Fact]
    public void RandomStreamsAreIndependentAndRecoverable()
    {
        var (engine, journal) = Create((command, _, draft) =>
        {
            if (command.CommandId == "with-extra-stream")
                draft.NextRandom("unrelated/entity/purpose");
            draft.Publish(FactFor("sample") with { Payload = JsonSerializer.SerializeToElement(draft.NextRandom("sample/tool/runtime")) });
        });
        var (baseline, _) = Create((_, _, draft) =>
            draft.Publish(FactFor("sample") with { Payload = JsonSerializer.SerializeToElement(draft.NextRandom("sample/tool/runtime")) }));
        engine.Submit(Command("with-extra-stream", 1));
        baseline.Submit(Command("baseline", 1));
        engine.RunNext();
        baseline.RunNext();

        Assert.Equal(baseline.GetCheckpoint().State.Get("sample")!.Value.GetUInt64(),
            engine.GetCheckpoint().State.Get("sample")!.Value.GetUInt64());
        Assert.Equal(2, engine.GetCheckpoint().RandomStates.Count);
        Assert.Equal(CanonicalJson.Hash(engine.GetCheckpoint()),
            CanonicalJson.Hash(SimulationReplay.Restore(null, journal.Records, new RecordingReducer())));
    }

    [Fact]
    public void ReplayRejectsAnAlteredTriggerWithTheSameIdAndKey()
    {
        var (engine, journal) = Create((command, _, draft) => draft.Publish(FactFor(command.CommandId)));
        engine.Submit(Command("scheduled", 4));
        var actual = engine.RunNext()!;
        var altered = actual with { Trigger = actual.Trigger! with { Command = Command("scheduled", 4) with { Target = "wrong" } } };

        Assert.Contains("differs", Assert.Throws<InvalidDataException>(() =>
            SimulationReplay.Restore(null, [journal.Records[0], altered], new RecordingReducer())).Message);
    }

    [Fact]
    public void TimeConversionIsCheckedAndPositiveDurationsDoNotRoundToZero()
    {
        Assert.Equal(1, SimDuration.FromTimeSpan(TimeSpan.FromTicks(1)).Microseconds);
        Assert.Equal(2, SimDuration.FromTimeSpan(TimeSpan.FromTicks(11)).Microseconds);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimTime(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimDuration.FromTimeSpan(TimeSpan.FromTicks(-1)));
        Assert.Throws<OverflowException>(() => new SimTime(long.MaxValue) + new SimDuration(1));
    }

    [Fact]
    public void CanonicalJsonOrdersObjectsAndNormalizesExactNumbers()
    {
        using var first = JsonDocument.Parse("{\"b\":1.000,\"a\":[2e1,-0.0,0.00000002,18446744073709551615]}");
        using var second = JsonDocument.Parse("{\"a\":[20,0,2E-8,18446744073709551615],\"b\":1}");
        using var duplicate = JsonDocument.Parse("{\"key\":1,\"key\":2}");
        Assert.Equal(CanonicalJson.Hash(first.RootElement), CanonicalJson.Hash(second.RootElement));
        Assert.Throws<JsonException>(() => CanonicalJson.Hash(duplicate.RootElement));
    }

    private static (SimulationEngine Engine, MemoryJournal Journal) Create(
        Action<CommandEnvelope, IReadView, ITransitionDraft> plan, IStateReducer? reducer = null,
        int maxEvents = 1_000, int maxDelta = 100, IDispatchPlanner? dispatchPlanner = null,
        Action<Exception>? observerError = null)
    {
        var manifest = new RunManifest(SimulationEngine.SchemaVersion, CanonicalJson.Hash("kernel-test"),
            CanonicalJson.Hash(SimulationState.Empty), SimulationEngine.KernelVersion,
            SimulationEngine.RandomAlgorithm, 12, SimulationEngine.TimeUnit, maxEvents, maxDelta);
        var journal = new MemoryJournal(manifest);
        var handlers = new Dictionary<string, ICommandHandler>(StringComparer.Ordinal) { ["test"] = new Handler(plan) };
        return (new SimulationEngine(manifest, journal, handlers, reducer ?? new RecordingReducer(),
            dispatchPlanners: dispatchPlanner is null ? null : [dispatchPlanner], observerError: observerError), journal);
    }

    private static CommandEnvelope Command(string id, long time = 0, EventPhase phase = EventPhase.Domain) =>
        new(id, "test", 1, "target", "test", new(time), phase, JsonSerializer.SerializeToElement(id));

    private static FactDraft FactFor(string id) =>
        new("recorded", 1, id, "test", JsonSerializer.SerializeToElement(id));

    private sealed class Handler(Action<CommandEnvelope, IReadView, ITransitionDraft> plan) : ICommandHandler
    {
        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft) => plan(command, view, draft);
    }

    private sealed class RecordingReducer(string? failureSubject = null) : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state) => fact.Subject == failureSubject
            ? throw new InvalidOperationException("reducer failed")
            : state.Set(fact.Subject, fact.Payload);
    }

    private sealed class TestDispatcher : IDispatchPlanner
    {
        public CommandEnvelope? Propose(IReadView view) =>
            view.Get("qualification") is not null && view.Get("dispatch") is null
            ? Command("dispatch", view.Now.Microseconds)
            : null;
    }

    private sealed class MemoryJournal(RunManifest manifest) : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash(manifest));

        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            Position = new(record.CommitSequence, CanonicalJson.Hash(new { Position.Hash, Record = record }));
            return Position;
        }
    }
}
