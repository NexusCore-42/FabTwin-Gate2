using System.Collections.Immutable;
using FabTwin.Contracts;

namespace FabTwin.Simulation;

internal sealed class KernelState
{
    private readonly Dictionary<string, ScheduledCommand> _pending = new(StringComparer.Ordinal);
    private PriorityQueue<ScheduledCommand, EventKey> _queue = new();
    private volatile SimulationCheckpoint _metadata;

    public KernelState(SimulationCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (checkpoint.NextSequence <= 0 || checkpoint.CommitSequence < 0 || checkpoint.StateVersion < 0 ||
            checkpoint.StateVersion > checkpoint.CommitSequence || checkpoint.InputCursor < 0 ||
            checkpoint.InputCursor > checkpoint.CommitSequence || checkpoint.EventsAtTime < 0 ||
            checkpoint.LastExecuted is { } last && (last.Time > checkpoint.Now ||
                last.Sequence <= 0 || last.Sequence >= checkpoint.NextSequence ||
                (last.Time == checkpoint.Now) != (checkpoint.EventsAtTime > 0)) ||
            checkpoint.LastExecuted is null && checkpoint.EventsAtTime != 0)
        {
            throw new InvalidDataException("The checkpoint has invalid kernel counters.");
        }

        var sequences = new HashSet<long>();
        foreach (var scheduled in checkpoint.Pending)
        {
            ValidateScheduled(scheduled, checkpoint.Now);
            if (scheduled.Key.Sequence >= checkpoint.NextSequence || !sequences.Add(scheduled.Key.Sequence) ||
                !checkpoint.IssuedCommandIds.Contains(scheduled.Command.CommandId) ||
                checkpoint.LastExecuted is { } executed && scheduled.Key.CompareTo(executed) <= 0 ||
                !_pending.TryAdd(scheduled.Command.CommandId, scheduled))
            {
                throw new InvalidDataException("The checkpoint contains conflicting scheduled commands.");
            }

            _queue.Enqueue(scheduled, scheduled.Key);
        }

        _metadata = checkpoint with
        {
            Pending = [],
            AcceptedInputs = checkpoint.AcceptedInputs.WithComparers(StringComparer.Ordinal),
            RandomStates = checkpoint.RandomStates.WithComparers(StringComparer.Ordinal),
            IssuedCommandIds = checkpoint.IssuedCommandIds.WithComparer(StringComparer.Ordinal)
        };
    }

    public SimulationCheckpoint Metadata => _metadata;
    public int PendingCount => _pending.Count;

    public SimulationCheckpoint Snapshot() => _metadata with
    {
        Pending = [.. _pending.Values.OrderBy(command => command.Key)]
    };

    public ScheduledCommand? Peek()
    {
        while (_queue.TryPeek(out var candidate, out _))
        {
            if (_pending.TryGetValue(candidate.Command.CommandId, out var live) && live.Key == candidate.Key)
                return live;
            _queue.Dequeue();
        }

        return null;
    }

    public SimulationCheckpoint Prepare(CommitRecord record, IStateReducer reducer, bool validateRecordedTrigger = false)
    {
        ValidateHeader(record);
        var inputs = _metadata.AcceptedInputs;
        if (record.Kind == CommitKind.Input)
        {
            var input = record.Input ?? throw InvalidRecord("Input command missing.");
            ValidateCommand(input);
            string fingerprint = CanonicalJson.Hash(input);
            if (record.Outcome == CommitOutcome.Accepted && !inputs.ContainsKey(input.CommandId) &&
                record.Added.Length == 1 && (ReferenceEquals(record.Added[0].Command, input) ||
                    validateRecordedTrigger && CanonicalJson.Hash(record.Added[0].Command) == fingerprint))
            {
                inputs = inputs.Add(input.CommandId, new InputReceipt(record.Added[0].Key.Sequence, fingerprint));
            }
            else if (record.Outcome != CommitOutcome.Duplicate || record.Added.Length != 0 ||
                !inputs.TryGetValue(input.CommandId, out var receipt) || receipt.Fingerprint != fingerprint)
            {
                throw InvalidRecord("Input receipt does not match the accepted command.");
            }
        }

        if (validateRecordedTrigger && record.Trigger is { } trigger &&
            CanonicalJson.Hash(trigger) != CanonicalJson.Hash(_pending[trigger.Command.CommandId]))
            throw InvalidRecord("Recorded trigger differs from the scheduled command.");

        var cancelled = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in record.Cancelled)
        {
            if (id == record.Trigger?.Command.CommandId || !_pending.ContainsKey(id) || !cancelled.Add(id))
                throw InvalidRecord($"Cannot cancel command '{id}'.");
        }

        long sequence = _metadata.NextSequence;
        var issued = _metadata.IssuedCommandIds;
        foreach (var scheduled in record.Added)
        {
            ValidateScheduled(scheduled, record.Now);
            string id = scheduled.Command.CommandId;
            if (scheduled.Key.Sequence != sequence || issued.Contains(id))
            {
                throw InvalidRecord($"Invalid identity or sequence for scheduled command '{id}'.");
            }

            int expectedDelta = scheduled.Key.Time != record.Now || record.LastExecuted?.Time != record.Now
                ? 0
                : checked(record.LastExecuted.Value.Delta + 1);
            if (scheduled.Key.Delta != expectedDelta)
                throw InvalidRecord("Scheduled command has an invalid causal round.");

            issued = issued.Add(id);
            sequence = checked(sequence + 1);
        }

        if (record.NextSequence != sequence)
            throw InvalidRecord("Next event sequence does not match scheduled work.");

        var state = _metadata.State;
        for (int i = 0; i < record.Facts.Length; i++)
        {
            var fact = record.Facts[i];
            if (fact.Id != new FactId(record.CommitSequence, i) || fact.OccurredAt != record.Now ||
                fact.CausationId != record.Trigger?.EventId)
                throw InvalidRecord("Fact identity, time or cause does not match its transaction.");

            state = reducer.Apply(fact, state) ?? throw InvalidRecord("The reducer returned no simulation state.");
        }

        var random = _metadata.RandomStates;
        string? previousStream = null;
        foreach (var change in record.RandomChanges)
        {
            if (string.IsNullOrWhiteSpace(change.Stream) ||
                previousStream is not null && string.CompareOrdinal(previousStream, change.Stream) >= 0)
                throw InvalidRecord("Random stream changes must have unique, ordered names.");
            random = random.SetItem(change.Stream, change.State);
            previousStream = change.Stream;
        }

        return new SimulationCheckpoint(record.CommitSequence, record.StateVersion, record.Now, record.LastExecuted,
            record.EventsAtTime, record.NextSequence, record.InputCursor, state, [], inputs, random, issued);
    }

    public void Apply(CommitRecord record, SimulationCheckpoint prepared)
    {
        if (record.Trigger is { } trigger)
            _pending.Remove(trigger.Command.CommandId);
        foreach (string id in record.Cancelled)
            _pending.Remove(id);
        foreach (var scheduled in record.Added)
        {
            _pending.Add(scheduled.Command.CommandId, scheduled);
            _queue.Enqueue(scheduled, scheduled.Key);
        }

        _metadata = prepared;

        // Limit retained references from cancelled or already consumed heap entries.
        if (_pending.Count == 0)
            _queue.Clear();
        else if (_queue.Count > Math.Max(64L, 2L * _pending.Count))
            _queue = new PriorityQueue<ScheduledCommand, EventKey>(_pending.Values.Select(item => (item, item.Key)));
    }

    public static void ValidateCommand(CommandEnvelope command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command.CommandId);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Type);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Target);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(command.SchemaVersion);
        if (!Enum.IsDefined(command.Phase) || command.ExpectedVersion < 0 ||
            command.Payload.ValueKind == System.Text.Json.JsonValueKind.Undefined)
            throw new ArgumentException("Invalid phase, version or command payload.", nameof(command));
    }

    private void ValidateHeader(CommitRecord record)
    {
        if (record.CommitSequence != checked(_metadata.CommitSequence + 1) ||
            record.BeforeStateVersion != _metadata.StateVersion || record.Now < _metadata.Now ||
            record.StateVersion != checked(_metadata.StateVersion + (record.Facts.IsEmpty ? 0 : 1)) ||
            record.InputCursor != checked(_metadata.InputCursor + (record.Kind == CommitKind.Input ? 1 : 0)))
        {
            throw InvalidRecord("Commit sequence, state version, input cursor or time is invalid.");
        }

        if (record.Kind == CommitKind.Execution)
        {
            var trigger = record.Trigger;
            var head = Peek();
            int count = record.Now == _metadata.Now ? checked(_metadata.EventsAtTime + 1) : 1;
            if (trigger is null || head is null || trigger.Key != head.Key ||
                trigger.Command.CommandId != head.Command.CommandId || trigger.Key.Time != record.Now ||
                record.LastExecuted != trigger.Key || record.EventsAtTime != count || record.Input is not null ||
                record.Outcome is not (CommitOutcome.Applied or CommitOutcome.Rejected))
                throw InvalidRecord("Execution is not for the head of the future event list.");

            if (record.Outcome == CommitOutcome.Rejected && (string.IsNullOrWhiteSpace(record.Reason) ||
                !record.Facts.IsEmpty || !record.Added.IsEmpty || !record.Cancelled.IsEmpty || !record.RandomChanges.IsEmpty))
                throw InvalidRecord("A rejected execution cannot change state, random streams or the event list.");
        }
        else
        {
            if (record.Trigger is not null || !record.Facts.IsEmpty || !record.RandomChanges.IsEmpty ||
                !record.Cancelled.IsEmpty || record.LastExecuted != _metadata.LastExecuted)
                throw InvalidRecord("A kernel commit cannot apply domain changes.");

            var head = Peek();
            bool valid = record.Kind switch
            {
                CommitKind.Input => record.Now == _metadata.Now && record.EventsAtTime == _metadata.EventsAtTime,
                CommitKind.Clock => record.Now > _metadata.Now && record.EventsAtTime == 0 &&
                    (head is null || head.Key.Time > record.Now) && record.Added.IsEmpty &&
                    record.Outcome == CommitOutcome.Applied && record.Input is null,
                CommitKind.Dispatch => record.Now == _metadata.Now && record.EventsAtTime == _metadata.EventsAtTime &&
                    (head is null || head.Key.Time > record.Now) && record.Added.Length == 1 &&
                    record.Added[0].Key.Time == record.Now && record.Outcome == CommitOutcome.Applied && record.Input is null,
                _ => false
            };
            if (!valid)
                throw InvalidRecord("Invalid kernel commit.");
        }
    }

    private static void ValidateScheduled(ScheduledCommand command, SimTime now)
    {
        ValidateCommand(command.Command);
        if (command.Key.Time != command.Command.Due || command.Key.Phase != command.Command.Phase ||
            command.Key.Time < now || command.Key.Delta < 0 || command.Key.Sequence <= 0)
            throw InvalidRecord("Invalid future event key.");
    }

    private static InvalidDataException InvalidRecord(string message) => new(message);
}
