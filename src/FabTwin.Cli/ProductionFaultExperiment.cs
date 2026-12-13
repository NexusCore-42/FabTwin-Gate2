using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Equipment;
using FabTwin.Persistence;

namespace FabTwin.Cli;

internal static partial class Gate2ScenarioRunner
{
    private sealed record FaultRule(string Id, string Origin, string FactType, string CommandType,
        string Target, JsonElement Payload, long DelayMicroseconds, int Occurrence = 1,
        string? Subject = null, long? Commit = null, string? Field = null, string? EqualsValue = null)
    {
        public bool Matches(Fact fact)
        {
            if (fact.Type != FactType || Subject != null && fact.Subject != Subject ||
                Commit != null && fact.Id.CommitSequence != Commit)
                return false;
            if (Field is null) return true;
            var value = fact.Payload;
            foreach (var part in Field.Split('.'))
            {
                if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(part, out var child))
                    value = child;
                else if (value.ValueKind == JsonValueKind.Array && int.TryParse(part, out var index) &&
                    index >= 0 && index < value.GetArrayLength())
                    value = value[index];
                else return false;
            }
            return value.ToString() == EqualsValue;
        }
    }

    private sealed class FaultExperiment(FaultRule[] rules)
    {
        private readonly int[] _counts = new int[rules.Length];
        private readonly HashSet<string> _submitted = new(StringComparer.Ordinal);
        private readonly HashSet<string> _applied = new(StringComparer.Ordinal);

        public void Observe(CommitRecord record, Action<CommandEnvelope> submit)
        {
            if (record.Trigger is { } trigger && _submitted.Contains(trigger.Command.CommandId) &&
                record.Outcome == CommitOutcome.Applied)
                _applied.Add(trigger.Command.CommandId);
            foreach (var fact in record.Facts)
            {
                for (int i = 0; i < rules.Length; i++)
                {
                    var rule = rules[i];
                    if (!rule.Matches(fact) || ++_counts[i] != rule.Occurrence) continue;
                    var due = new SimTime(checked(record.Now.Microseconds + rule.DelayMicroseconds));
                    var id = "experiment/" + rule.Id;
                    var source = FormattableString.Invariant($"fact/{record.CommitSequence}/{fact.Id.FactIndex}");
                    submit(new CommandEnvelope(id, rule.CommandType, 1, rule.Target,
                        rule.Origin, due, EventPhase.Availability, rule.Payload, source, fact.CorrelationId ?? source));
                    _submitted.Add(id);
                }
            }
        }

        public JsonElement Capture(SimulationCheckpoint checkpoint)
        {
            var progress = rules.Select((rule, index) =>
            {
                var id = "experiment/" + rule.Id;
                var pending = checkpoint.Pending.SingleOrDefault(item => item.Command.CommandId == id);
                return new
                {
                    rule.Id, rule.Occurrence, matches = _counts[index], triggered = _submitted.Contains(id),
                    applied = _applied.Contains(id), scheduledCommandId = pending?.Command.CommandId,
                    remainingMicroseconds = pending?.Key.Time.Microseconds - checkpoint.Now.Microseconds
                };
            });
            return CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(new
                { version = 1, rulesHash = CanonicalJson.Hash(rules), progress }));
        }

        // Rebuild counters and derive the exact input sequence without submitting commands.
        // The saved pending queue already contains every delayed, unexecuted injection.
        public void Restore(IEnumerable<CommitRecord> history, StoredSnapshot snapshot)
        {
            var expected = new Queue<CommandEnvelope>();
            foreach (var record in history)
            {
                if (record.Kind == CommitKind.Input)
                {
                    if (!expected.TryDequeue(out var command) || record.Outcome != CommitOutcome.Accepted ||
                        CanonicalJson.Hash(command) != CanonicalJson.Hash(record.Input))
                        throw new InvalidDataException("Unexpected injected input in the journal prefix.");
                    continue;
                }
                if (expected.Count > 0)
                    throw new InvalidDataException("A required fault injection is missing from the journal prefix.");
                Observe(record, expected.Enqueue);
            }
            if (expected.Count > 0 || CanonicalJson.Hash(Capture(snapshot.Checkpoint)) != CanonicalJson.Hash(snapshot.ExperimentState))
                throw new InvalidDataException("Fault rules, progress or pending injections differ from the journal prefix.");
        }

        public void RequireApplied()
        {
            if (_applied.Count != rules.Length)
                throw new InvalidDataException("Unmatched, unexecuted or rejected injection: " +
                    string.Join(", ", rules.Where(r => !_applied.Contains("experiment/" + r.Id)).Select(r => r.Id)));
        }
    }

    internal static int InjectProduction(string scenarioPath, string journal, string rulesPath,
        string? snapshot = null, long? pauseAt = null)
    {
        var scenario = Gate3bScenarioConfiguration.Load(scenarioPath);
        var rules = CanonicalJson.Deserialize<FaultRule[]>(File.ReadAllBytes(rulesPath));
        if (rules.Length == 0 || rules.Any(r => r is null || string.IsNullOrWhiteSpace(r.Id) ||
            string.IsNullOrWhiteSpace(r.Origin) || string.IsNullOrWhiteSpace(r.Target) ||
            string.IsNullOrWhiteSpace(r.FactType) || r.Occurrence < 1 || r.DelayMicroseconds < 0 ||
            r.Commit is <= 0 || (r.Field is null) != (r.EqualsValue is null) ||
            r.Payload.ValueKind != JsonValueKind.Object ||
            r.CommandType is not (EquipmentCommands.Fault or EquipmentCommands.Recover or
                FleetCommands.SetHealth or FleetCommands.SetEndpoint or FleetCommands.Recover)) ||
            rules.DistinctBy(r => r.Id).Count() != rules.Length)
            throw new InvalidDataException("Expected distinct, named fault rules with supported commands and positive occurrences.");

        var configuration = scenario.Logistics.Scenario;
        if (pauseAt is { } at && (at < 0 || at > configuration.UntilMicroseconds || snapshot is null ||
            File.Exists(snapshot) || string.Equals(Path.GetFullPath(snapshot), Path.GetFullPath(journal), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Provide a valid time and a new, distinct snapshot path.");
        if (configuration.Commands.Any(command => command.CommandId.StartsWith("experiment/", StringComparison.Ordinal)))
            throw new InvalidDataException("The experiment/ input namespace is reserved for fault rules.");

        var experiment = new FaultExperiment(rules);
        var horizon = new SimTime(pauseAt ?? configuration.UntilMicroseconds);
        var fingerprint = CanonicalJson.Hash(new { scenario, rules });
        using (var session = CreateSession(configuration, ProductionModelVersion, fingerprint, journal,
                   scenario.Logistics.Fleet, scenario, pauseAt is null ? snapshot : null, experiment))
        {
            while (session.Engine.RunNextThrough(horizon) is { } record)
                experiment.Observe(record, command => session.Engine.Submit(command));
            if (pauseAt is not null)
            {
                var checkpoint = session.QueryState();
                var state = experiment.Capture(checkpoint);
                new JsonSnapshotStore(snapshot!).SaveNew(checkpoint, session.Position, state);
                Console.WriteLine(JsonSerializer.Serialize(new { status = "paused", nowMicroseconds = checkpoint.Now.Microseconds,
                    commit = checkpoint.CommitSequence, journalHash = session.Position.Hash, experiment = state }));
                return 0;
            }
            session.Resume();
        }
        experiment.RequireApplied();
        return ReplayProduction(journal, []);
    }
}
