using System.Text.Json;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Simulation;

namespace FabTwin.Cli;

internal sealed class ScenarioModel : ICommandHandler, IStateReducer
{
    private const string RecordCommand = "scenario.record";
    private const string RecordedFact = "scenario.recorded";

    internal IReadOnlyDictionary<string, ICommandHandler> Handlers =>
        new Dictionary<string, ICommandHandler>(StringComparer.Ordinal) { [RecordCommand] = this };

    internal static RunManifest Manifest(ScenarioConfiguration scenario) => new(
        scenario.SchemaVersion,
        CanonicalJson.Hash(scenario),
        CanonicalJson.Hash(SimulationState.Empty),
        SimulationEngine.KernelVersion,
        SimulationEngine.RandomAlgorithm,
        scenario.Seed,
        SimulationEngine.TimeUnit,
        scenario.MaxEventsPerTime,
        scenario.MaxDelta);

    internal static CommandEnvelope Command(ScenarioCommand command) => new(
        command.Id,
        RecordCommand,
        1,
        command.Id,
        "scenario",
        new SimTime(command.AtMicroseconds),
        command.Phase,
        JsonSerializer.SerializeToElement(new RecordPayload(command.Message, command.Then, command.RandomStream)));

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        if (command.SchemaVersion != 1)
        {
            draft.Reject("Unsupported scenario command version.");
            return;
        }

        var payload = command.Payload.Deserialize<RecordPayload>() ??
            throw new InvalidDataException("Scenario command has no record payload.");
        ulong? sample = payload.RandomStream is null ? null : draft.NextRandom(payload.RandomStream);
        draft.Publish(new FactDraft(RecordedFact, 1, command.Target, "scenario",
            JsonSerializer.SerializeToElement(new RecordResult(payload.Message, sample))));

        if (payload.Then is not null)
        {
            var childId = $"{command.CommandId}/then";
            draft.Schedule(new CommandEnvelope(
                childId,
                RecordCommand,
                1,
                childId,
                "scenario",
                view.Now,
                EventPhase.Domain,
                JsonSerializer.SerializeToElement(new RecordPayload(payload.Then, null, payload.RandomStream)),
                CorrelationId: command.CorrelationId ?? command.CommandId));
        }
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (fact.Type != RecordedFact || fact.Module != "scenario" || fact.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported scenario fact '{fact.Type}' version {fact.SchemaVersion}.");
        return state.Set(fact.Subject, fact.Payload);
    }

    private sealed record RecordPayload(string Message, string? Then, string? RandomStream);
    private sealed record RecordResult(string Message, ulong? RandomSample);
}
