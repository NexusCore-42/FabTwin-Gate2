using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FabTwin.Contracts;

namespace FabTwin.Simulation;

internal sealed class TransitionDraft(SimTime now, RunManifest manifest, IReadOnlyDictionary<string, ulong> randomStates)
    : ITransitionDraft
{
    private readonly List<FactDraft> _facts = [];
    private readonly List<CommandEnvelope> _scheduled = [];
    private readonly List<string> _cancelled = [];
    private readonly SortedDictionary<string, ulong> _random = new(StringComparer.Ordinal);
    private readonly int _writerThread = Environment.CurrentManagedThreadId;
    private bool _sealed;

    public IReadOnlyList<FactDraft> Facts => _facts;
    public IReadOnlyList<CommandEnvelope> Scheduled => _scheduled;
    public IReadOnlyList<string> Cancelled => _cancelled;
    public string? Rejection { get; private set; }

    public void Publish(FactDraft fact)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentException.ThrowIfNullOrWhiteSpace(fact.Type);
        ArgumentException.ThrowIfNullOrWhiteSpace(fact.Subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(fact.Module);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fact.SchemaVersion);
        _facts.Add(fact with { Payload = fact.Payload.Clone() });
    }

    public void Schedule(CommandEnvelope command)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(command);
        KernelState.ValidateCommand(command);
        if (command.Due < now)
            throw new ArgumentOutOfRangeException(nameof(command), "Cannot schedule in the past.");

        _scheduled.Add(command with { Payload = command.Payload.Clone() });
    }

    public void ScheduleAt(CommandEnvelope command, SimTime due) => Schedule(command with { Due = due });
    public void ScheduleAfter(CommandEnvelope command, SimDuration delay) => ScheduleAt(command, now + delay);

    public void Cancel(string commandId)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        _cancelled.Add(commandId);
    }

    public ulong NextRandom(string stream)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        if (!_random.TryGetValue(stream, out ulong state) && !randomStates.TryGetValue(stream, out state))
        {
            var seedMaterial = Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"{manifest.Seed}:{manifest.ScenarioHash.Length}:{manifest.ScenarioHash}:{stream}"));
            state = BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(seedMaterial));
        }

        unchecked
        {
            // SplitMix64 stores the pre-mixing counter independently for each named stream.
            state += 0x9E3779B97F4A7C15UL;
            _random[stream] = state;
            ulong mixed = state;
            mixed = (mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9UL;
            mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EBUL;
            return mixed ^ (mixed >> 31);
        }
    }

    public void Reject(string reason)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Rejection = reason;
    }

    public ImmutableArray<RandomChange> RandomChanges() =>
        [.. _random.Select(pair => new RandomChange(pair.Key, pair.Value))];

    public void Seal() => _sealed = true;

    private void EnsureOpen()
    {
        if (_sealed || Rejection is not null || _writerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The command draft is closed.");
    }
}
