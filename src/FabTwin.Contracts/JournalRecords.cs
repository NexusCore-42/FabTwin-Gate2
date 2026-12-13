using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FabTwin.Contracts;

public sealed record RunManifest(
    int SchemaVersion,
    string ScenarioHash,
    string InitialStateHash,
    string KernelVersion,
    string RandomAlgorithm,
    ulong Seed,
    string TimeUnit,
    int MaxEventsPerTime,
    int MaxDelta,
    string ModelVersion = "gate1-core-v1",
    string PolicyVersion = "none");

public enum CommitKind
{
    Input,
    Execution,
    Clock,
    Dispatch
}

public enum CommitOutcome
{
    Accepted,
    Duplicate,
    Applied,
    Rejected
}

public sealed record RandomChange(string Stream, ulong State);

public sealed record CommitRecord(
    long CommitSequence,
    long BeforeStateVersion,
    long StateVersion,
    CommitKind Kind,
    CommitOutcome Outcome,
    SimTime Now,
    ScheduledCommand? Trigger,
    CommandEnvelope? Input,
    string? Reason,
    ImmutableArray<Fact> Facts,
    ImmutableArray<ScheduledCommand> Added,
    ImmutableArray<string> Cancelled,
    long NextSequence,
    long InputCursor,
    EventKey? LastExecuted,
    int EventsAtTime,
    ImmutableArray<RandomChange> RandomChanges);

public sealed record InputReceipt(long Sequence, string Fingerprint);

public sealed record SimulationCheckpoint(
    long CommitSequence,
    long StateVersion,
    SimTime Now,
    EventKey? LastExecuted,
    int EventsAtTime,
    long NextSequence,
    long InputCursor,
    SimulationState State,
    ImmutableArray<ScheduledCommand> Pending,
    ImmutableSortedDictionary<string, InputReceipt> AcceptedInputs,
    ImmutableSortedDictionary<string, ulong> RandomStates,
    ImmutableSortedSet<string> IssuedCommandIds)
{
    public static SimulationCheckpoint Empty(SimulationState? initialState = null) => new(
        0, 0, default, null, 0, 1, 0, initialState ?? SimulationState.Empty, [],
        ImmutableSortedDictionary.Create<string, InputReceipt>(StringComparer.Ordinal),
        ImmutableSortedDictionary.Create<string, ulong>(StringComparer.Ordinal),
        ImmutableSortedSet.Create<string>(StringComparer.Ordinal));
}

public sealed record JournalPosition(long CommitSequence, string Hash);
public sealed record StoredSnapshot(SimulationCheckpoint Checkpoint, JournalPosition Position)
{
    // Optional experiment metadata is covered by the snapshot hash, outside domain state.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? ExperimentState { get; init; }
}
