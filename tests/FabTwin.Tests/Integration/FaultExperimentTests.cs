using FabTwin.Equipment;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class FaultExperimentTests
{
    [Fact]
    public async Task MatchingCommittedFactsInjectOnceAndReferenceTheirCause()
    {
        using var fixture = new IntegrationFixture();
        var folder = Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance");
        var journal = fixture.At("injected.jsonl");
        var rules = Path.Combine(folder, "gate3br_chamber_rules.json");
        var scenario = Path.Combine(folder, "gate3br_minimal.yaml");
        var run = await IntegrationFixture.RunAsync("gate3b-inject", scenario, journal, rules);
        run.AssertSuccess();
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3b-replay", journal));
        var rows = JsonlJournal.Read(journal).Entries.Select(e => e.Record).ToArray();
        var facts = rows.SelectMany(r => r.Facts).ToArray();
        var paused = Assert.Single(facts, f => f.Type == EquipmentFacts.WorkPaused);
        var recovery = Assert.Single(rows, r => r.Input?.CommandId == "experiment/recover-first-etch");
        Assert.Equal($"fact/{paused.Id.CommitSequence}/{paused.Id.FactIndex}", recovery.Input!.CausationId);
        Assert.Single(facts, f => f.Type == EquipmentFacts.WorkResumed);
        Assert.Single(facts, f => f.Type == EquipmentFacts.ProcessingCompleted);
        var unmatched = fixture.Write("unmatched.json", File.ReadAllText(rules).Replace("ProcessingStarted", "MissingFact"));
        var failure = await IntegrationFixture.RunAsync("gate3b-inject", scenario, fixture.At("miss.jsonl"), unmatched);
        Assert.Equal(1, failure.ExitCode);
    }
}
