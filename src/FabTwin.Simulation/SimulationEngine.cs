using System.Collections.Immutable;
using System.Diagnostics;
using FabTwin.Contracts;

namespace FabTwin.Simulation;

public sealed class SimulationEngine : ISimulationRunner, ICommandIngress, ISimClock
{
    public const int SchemaVersion = 1;
    public const string KernelVersion = "1.0.0";
    public const string RandomAlgorithm = "splitmix64-sha256-v1";
    public const string TimeUnit = "us";

    private readonly RunManifest _manifest;
    private readonly ICommitJournal _journal;
    private readonly ImmutableDictionary<string, ICommandHandler> _handlers;
    private readonly ImmutableArray<IDispatchPlanner> _dispatchPlanners;
    private readonly IStateReducer _reducer;
    private readonly KernelState _kernel;
    private readonly CommittedEventBus _events;
    private readonly object _snapshotLock = new();
    private int _writing;
    private bool _faulted;

    public SimulationEngine(RunManifest manifest, ICommitJournal journal,
        IReadOnlyDictionary<string, ICommandHandler> handlers, IStateReducer reducer,
        SimulationCheckpoint? checkpoint = null, IEnumerable<IDispatchPlanner>? dispatchPlanners = null,
        Action<Exception>? observerError = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(reducer);
        if (manifest.SchemaVersion != SchemaVersion || manifest.KernelVersion != KernelVersion ||
            manifest.RandomAlgorithm != RandomAlgorithm || manifest.TimeUnit != TimeUnit ||
            manifest.MaxEventsPerTime <= 0 || manifest.MaxDelta < 0 ||
            string.IsNullOrWhiteSpace(manifest.ModelVersion) || string.IsNullOrWhiteSpace(manifest.PolicyVersion) ||
            !IsSha256(manifest.ScenarioHash) || !IsSha256(manifest.InitialStateHash))
            throw new ArgumentException("Incompatible simulation manifest.", nameof(manifest));

        var initial = checkpoint ?? SimulationCheckpoint.Empty();
        if (initial.CommitSequence != journal.Position.CommitSequence ||
            initial.CommitSequence == 0 && manifest.InitialStateHash != CanonicalJson.Hash(initial.State))
            throw new ArgumentException("The checkpoint does not match the journal or initial state.", nameof(checkpoint));

        _manifest = manifest;
        _journal = journal;
        _handlers = handlers.ToImmutableDictionary(StringComparer.Ordinal);
        _dispatchPlanners = dispatchPlanners is null ? [] : [.. dispatchPlanners];
        _reducer = reducer;
        _kernel = new(initial);
        _events = new(observerError);
    }

    public SimTime Now => _kernel.Metadata.Now;
    public IEventBus Events => _events;
    public bool IsFaulted => _faulted;
    public TimeSpan DispatchElapsed { get; private set; }
    public TimeSpan ReductionElapsed { get; private set; }
    public long ExecutedEvents { get; private set; }
    public int PeakPending { get; private set; }

    public SimulationCheckpoint GetCheckpoint()
    {
        lock (_snapshotLock)
            return _kernel.Snapshot();
    }

    public long Submit(CommandEnvelope command)
    {
        EnterWriter();
        try
        {
            ArgumentNullException.ThrowIfNull(command);
            KernelState.ValidateCommand(command);
            var input = command with { Payload = command.Payload.Clone() };
            var current = _kernel.Metadata;
            if (current.AcceptedInputs.TryGetValue(input.CommandId, out var accepted))
            {
                if (accepted.Fingerprint != CanonicalJson.Hash(input))
                    throw new ArgumentException($"Input ID '{input.CommandId}' was reused with different content.", nameof(command));
                Commit(NewRecord(CommitKind.Input, CommitOutcome.Duplicate, Now) with
                {
                    Input = input,
                    InputCursor = checked(current.InputCursor + 1)
                });
                return accepted.Sequence;
            }

            if (input.Due < Now)
                throw new ArgumentOutOfRangeException(nameof(command), "Cannot submit a command in the past.");
            if (current.IssuedCommandIds.Contains(input.CommandId))
                throw new ArgumentException($"Command ID '{input.CommandId}' is already used.", nameof(command));

            var scheduled = CreateScheduled(input, Now, current.LastExecuted, current.NextSequence, []);
            Commit(NewRecord(CommitKind.Input, CommitOutcome.Accepted, Now) with
            {
                Input = input,
                Added = [scheduled],
                NextSequence = checked(current.NextSequence + 1),
                InputCursor = checked(current.InputCursor + 1)
            });
            return scheduled.Key.Sequence;
        }
        finally
        {
            ExitWriter();
        }
    }

    public CommitRecord? RunNext() => RunNextThrough(null);

    // A pause between events must not create a synthetic Clock commit.
    public CommitRecord? RunNextThrough(SimTime? horizon) => RunBoundary(horizon, false);

    // Dispatch is itself a journal commit. A commit debugger can stop before its execution.
    public CommitRecord? RunBoundary(SimTime? horizon, bool singleCommit)
    {
        EnterWriter();
        try
        {
            if (horizon is { } limit && limit < Now)
                throw new ArgumentOutOfRangeException(nameof(horizon));
            var next = FindNext(out var dispatch);
            if (singleCommit && dispatch is not null)
                return dispatch;
            return next is null || horizon is { } end && next.Key.Time > end ? null : Execute(next);
        }
        catch (Exception)
        {
            _faulted = true;
            throw;
        }
        finally
        {
            ExitWriter();
        }
    }

    public void RunUntil(SimTime time)
    {
        EnterWriter();
        try
        {
            if (time < Now)
                throw new ArgumentOutOfRangeException(nameof(time), "Cannot run to a time in the past.");
            try
            {
                while (FindNext() is { } next && next.Key.Time <= time)
                    Execute(next);

                if (Now < time)
                {
                    Commit(NewRecord(CommitKind.Clock, CommitOutcome.Applied, time) with { EventsAtTime = 0 });
                }
            }
            catch (Exception)
            {
                _faulted = true;
                throw;
            }
        }
        finally
        {
            ExitWriter();
        }
    }

    private ScheduledCommand? FindNext() => FindNext(out _);

    private ScheduledCommand? FindNext(out CommitRecord? dispatch)
    {
        dispatch = null;
        var next = _kernel.Peek();
        var current = _kernel.Metadata;
        if (_dispatchPlanners.IsEmpty || next?.Key.Time == Now || current.LastExecuted?.Time != Now)
            return next;

        var view = new ReadView(Now, current.StateVersion, current.State);
        foreach (var planner in _dispatchPlanners)
        {
            var start = Stopwatch.GetTimestamp();
            var command = planner.Propose(view);
            DispatchElapsed += Stopwatch.GetElapsedTime(start);
            if (command is null)
                continue;

            KernelState.ValidateCommand(command);
            if (command.Due != Now)
                throw new InvalidOperationException("Dispatch proposals must be scheduled at the current simulation time.");

            string parentId = FormattableString.Invariant($"event:{current.LastExecuted.Value.Sequence}");
            var proposal = command with { CausationId = parentId, Payload = command.Payload.Clone() };
            var scheduled = CreateScheduled(proposal, Now, current.LastExecuted, current.NextSequence, [parentId]);
            dispatch = NewRecord(CommitKind.Dispatch, CommitOutcome.Applied, Now) with
            {
                Added = [scheduled],
                NextSequence = checked(current.NextSequence + 1)
            };
            Commit(dispatch);
            return scheduled;
        }

        return next;
    }

    private CommitRecord Execute(ScheduledCommand next)
    {
        var current = _kernel.Metadata;
        int eventsAtTime = next.Key.Time == Now ? checked(current.EventsAtTime + 1) : 1;
        if (eventsAtTime > _manifest.MaxEventsPerTime || next.Key.Delta > _manifest.MaxDelta)
            throw new SimulationLimitException(next);

        var command = next.Command;
        var draft = new TransitionDraft(next.Key.Time, _manifest, current.RandomStates);
        _events.Begin(draft);
        try
        {
            if (_handlers.TryGetValue(command.Type, out var handler))
                handler.Plan(command, new ReadView(next.Key.Time, current.StateVersion, current.State), draft);
            else
                draft.Reject($"No handler is registered for '{command.Type}'.");
        }
        finally
        {
            draft.Seal();
            _events.End();
        }

        var record = NewRecord(CommitKind.Execution,
            draft.Rejection is null ? CommitOutcome.Applied : CommitOutcome.Rejected, next.Key.Time) with
        {
            Trigger = next,
            LastExecuted = next.Key,
            EventsAtTime = eventsAtTime,
            Reason = draft.Rejection
        };
        if (draft.Rejection is null)
            record = WithDraft(record, next, draft);

        Commit(record);
        return record;
    }

    private static CommitRecord WithDraft(CommitRecord record, ScheduledCommand trigger, TransitionDraft draft)
    {
        var parent = trigger.Command;
        string correlation = parent.CorrelationId ?? parent.CommandId;
        var facts = draft.Facts.Select((fact, index) => new Fact(new FactId(record.CommitSequence, index),
            fact.Type, fact.SchemaVersion, fact.Subject, fact.Module, record.Now, fact.Payload,
            trigger.EventId, correlation)).ToImmutableArray();
        var chain = trigger.CausalChain.Add(trigger.EventId);
        if (chain.Length > 8)
            chain = chain.RemoveAt(0);
        long sequence = record.NextSequence;
        var scheduled = ImmutableArray.CreateBuilder<ScheduledCommand>(draft.Scheduled.Count);
        foreach (var command in draft.Scheduled)
        {
            var followUp = command with { CausationId = trigger.EventId, CorrelationId = command.CorrelationId ?? correlation };
            scheduled.Add(CreateScheduled(followUp, record.Now, trigger.Key, sequence, chain));
            sequence = checked(sequence + 1);
        }

        return record with
        {
            StateVersion = checked(record.StateVersion + (facts.IsEmpty ? 0 : 1)),
            Facts = facts,
            Added = scheduled.MoveToImmutable(),
            Cancelled = [.. draft.Cancelled],
            NextSequence = sequence,
            RandomChanges = draft.RandomChanges()
        };
    }

    private CommitRecord NewRecord(CommitKind kind, CommitOutcome outcome, SimTime time)
    {
        var current = _kernel.Metadata;
        return new(checked(current.CommitSequence + 1), current.StateVersion, current.StateVersion, kind,
            outcome, time, null, null, null, [], [], [], current.NextSequence, current.InputCursor,
            current.LastExecuted, current.EventsAtTime, []);
    }

    private void Commit(CommitRecord record)
    {
        var start = Stopwatch.GetTimestamp();
        var prepared = _kernel.Prepare(record, _reducer);
        ReductionElapsed += Stopwatch.GetElapsedTime(start);
        try
        {
            var position = _journal.Append(record);
            if (position.CommitSequence != record.CommitSequence || _journal.Position != position)
                throw new InvalidDataException("The journal did not acknowledge the expected commit.");
            lock (_snapshotLock)
                _kernel.Apply(record, prepared);
            PeakPending = Math.Max(PeakPending, _kernel.PendingCount);
            if (record.Kind == CommitKind.Execution)
                ExecutedEvents++;
        }
        catch (Exception)
        {
            _faulted = true;
            throw;
        }

        if (!record.Facts.IsEmpty)
            _events.Notify(new FactBatch(record.CommitSequence, record.StateVersion, record.Facts, prepared.State));
    }

    private static ScheduledCommand CreateScheduled(CommandEnvelope command, SimTime now, EventKey? parent,
        long sequence, ImmutableArray<string> chain)
    {
        int delta = command.Due == now && parent is { } key && key.Time == now ? checked(key.Delta + 1) : 0;
        return new(command, new EventKey(command.Due, delta, command.Phase, sequence), chain);
    }

    private void EnterWriter()
    {
        if (Interlocked.CompareExchange(ref _writing, 1, 0) != 0)
            throw new InvalidOperationException("Concurrent or reentrant simulation writes are not allowed.");
        if (_faulted)
        {
            ExitWriter();
            throw new InvalidOperationException("The simulation stopped at a commit boundary. Restore from its journal before continuing.");
        }
    }

    private void ExitWriter() => Volatile.Write(ref _writing, 0);

    private static bool IsSha256(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private sealed record ReadView(SimTime Now, long StateVersion, SimulationState State) : IReadView
    {
        public System.Text.Json.JsonElement? Get(string key) => State.Get(key);
    }
}

public sealed class SimulationLimitException(ScheduledCommand command) : InvalidOperationException(
    FormattableString.Invariant($"Work limit exceeded at {command.Key.Time.Microseconds} us, delta {command.Key.Delta}. Cause: {string.Join(" -> ", command.CausalChain.Add(command.EventId))} ({command.Command.CommandId})."))
{
    public ScheduledCommand Command { get; } = command;
}
