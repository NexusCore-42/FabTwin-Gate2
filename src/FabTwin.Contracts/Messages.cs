using System.Collections.Immutable;
using System.Text.Json;

namespace FabTwin.Contracts;

public sealed record CommandEnvelope(
    string CommandId,
    string Type,
    int SchemaVersion,
    string Target,
    string Source,
    SimTime Due,
    EventPhase Phase,
    JsonElement Payload,
    string? CausationId = null,
    string? CorrelationId = null,
    long? ExpectedVersion = null);

public sealed record ScheduledCommand(CommandEnvelope Command, EventKey Key, ImmutableArray<string> CausalChain)
{
    public string EventId => FormattableString.Invariant($"event:{Key.Sequence}");
}

public sealed record FactDraft(string Type, int SchemaVersion, string Subject, string Module, JsonElement Payload);

public readonly record struct FactId(long CommitSequence, int FactIndex);

public sealed record Fact(
    FactId Id,
    string Type,
    int SchemaVersion,
    string Subject,
    string Module,
    SimTime OccurredAt,
    JsonElement Payload,
    string CausationId,
    string? CorrelationId);

public sealed record FactBatch(
    long CommitSequence,
    long StateVersion,
    ImmutableArray<Fact> Facts,
    SimulationState State);
