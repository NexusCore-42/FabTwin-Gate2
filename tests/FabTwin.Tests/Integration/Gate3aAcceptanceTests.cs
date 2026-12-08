using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3aAcceptanceTests
{
    [Fact]
    public async Task IntegratedScenarioProducesAuditableDeterministicReports()
    {
        using var fixture = new IntegrationFixture();
        var path = ScenarioPath("integrated");
        var first = fixture.At("first.jsonl");
        var second = fixture.At("second.jsonl");
        var reports = fixture.At("reports");
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, first, "--report-dir", reports);
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3a-replay", first));
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3a-run", path, second));
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));

        var entries = JsonlJournal.Read(first).Entries;
        using var invariant = ReadReport(reports, "invariants-report.json");
        Assert.True(invariant.RootElement.GetProperty("passed").GetBoolean());
        Assert.Empty(invariant.RootElement.GetProperty("violations").EnumerateArray());
        Assert.Equal(entries.Count(entry => !entry.Record.Facts.IsEmpty),
            invariant.RootElement.GetProperty("checkedFactBatches").GetInt64());
        using var summary = ReadReport(reports, "simulation-summary.json");
        Assert.Equal(run.StandardOutput.Trim(), summary.RootElement.GetRawText());
        var metrics = summary.RootElement.GetProperty("metrics");
        Assert.Equal(2, metrics.GetProperty("orderCount").GetInt32());
        Assert.Equal(1, metrics.GetProperty("completedOrders").GetInt32());
        Assert.Equal(1, metrics.GetProperty("cancelledOrders").GetInt32());
        Assert.Equal(2, metrics.GetProperty("recoveredOrders").GetInt32());
        Assert.True(metrics.GetProperty("stockerFullWaitMicroseconds").GetInt64() > 0);
        Assert.True(metrics.GetProperty("totalTrafficBlockedMicroseconds").GetInt64() > 0);
        Assert.True(metrics.GetProperty("controlZoneWaitCount").GetInt64() > 0);
        Assert.True(metrics.GetProperty("schedulerQueuePeak").GetInt32() > 0);
        Assert.Equal(entries.Sum(entry => entry.Record.Facts.Length), metrics.GetProperty("factCount").GetInt64());
        var facts = entries.SelectMany(entry => entry.Record.Facts).ToArray();
        Assert.Equal(2, facts.Count(fact => fact.Type == FleetModule.RecoveryRequiredFact));
        Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierRetargetedFact);
        Assert.Equal(4, facts.Count(fact => fact.Type == MaterialModule.CarrierMovedFact));

        using var performance = ReadReport(reports, "performance-baseline.json");
        Assert.Equal(new FileInfo(first).Length, performance.RootElement.GetProperty("journalBytes").GetInt64());
        Assert.True(performance.RootElement.GetProperty("executionWallMilliseconds").GetDecimal() > 0);
        using var waits = ReadReport(reports, "wait-for.json");
        Assert.False(waits.RootElement.GetProperty("hasClosedCycle").GetBoolean());
    }

    [Fact]
    public async Task ClosedRingDiagnosesActualNodeOwnersWithNoRelease()
    {
        using var fixture = new IntegrationFixture();
        var path = ScenarioPath("deadlock");
        var journal = fixture.At("deadlock.jsonl");
        var reports = fixture.At("reports");
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, journal, "--report-dir", reports);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3a-replay", journal));
        using var result = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("deadlocked", result.RootElement.GetProperty("status").GetString());
        Assert.True(result.RootElement.GetProperty("invariantsPassed").GetBoolean());
        using var waits = ReadReport(reports, "wait-for.json");
        Assert.True(waits.RootElement.GetProperty("hasClosedCycle").GetBoolean());
        Assert.False(waits.RootElement.GetProperty("hasReleaseScheduled").GetBoolean());
        var cycle = Assert.Single(waits.RootElement.GetProperty("cycles").EnumerateArray());
        Assert.Equal(new[] { "oht-a", "oht-b" }, cycle.GetProperty("vehicles").EnumerateArray()
            .Select(item => item.GetString()).ToArray());
        Assert.Equal(2, waits.RootElement.GetProperty("traffic").GetArrayLength());
        Assert.DoesNotContain(JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts),
            fact => fact.Type == FleetModule.SegmentEnteredFact);
    }

    [Theory]
    [InlineData("normal_transport", "travelMicroseconds: 10", "travelMicroseconds: 17")]
    [InlineData("normal_transport", "\"dockDelay\":{\"microseconds\":2}", "\"dockDelay\":{\"microseconds\":5}")]
    [InlineData("loaded_oht_fault", "atMicroseconds: 6", "atMicroseconds: 8")]
    public async Task TimingChangesRetainEventDrivenCompletionAndShiftActualExecution(
        string scenario, string originalText, string changedText)
    {
        using var fixture = new IntegrationFixture();
        var scenarioPath = ScenarioPath(scenario);
        var original = await IntegrationFixture.RunAsync("gate3a-run", scenarioPath, fixture.At("original.jsonl"));
        Assert.True(original.ExitCode == 0, original.StandardError + original.StandardOutput);
        var yaml = File.ReadAllText(scenarioPath);
        var changed = yaml.Replace(originalText, changedText, StringComparison.Ordinal);
        Assert.NotEqual(yaml, changed);
        var path = fixture.Write("different-timing.yaml", changed);
        var revised = await IntegrationFixture.RunAsync("gate3a-run", path, fixture.At("revised.jsonl"));
        Assert.True(revised.ExitCode == 0, revised.StandardError + revised.StandardOutput);
        using var first = JsonDocument.Parse(original.StandardOutput);
        using var second = JsonDocument.Parse(revised.StandardOutput);
        Assert.True(second.RootElement.GetProperty("invariantsPassed").GetBoolean());
        var originalFinish = FinishTimes(first);
        var changedFinish = FinishTimes(second);
        Assert.Equal(originalFinish.Keys, changedFinish.Keys);
        Assert.Contains(originalFinish, order => changedFinish[order.Key] != order.Value);
    }

    [Fact]
    public async Task ChangingInitialVehicleNodesChangesNearestVehicleAssignments()
    {
        using var fixture = new IntegrationFixture();
        var yaml = File.ReadAllText(ScenarioPath("normal_transport"))
            .Replace("initialNode: stock-node", "initialNode: swap-node", StringComparison.Ordinal)
            .Replace("initialNode: buffer-node", "initialNode: stock-node", StringComparison.Ordinal)
            .Replace("initialNode: swap-node", "initialNode: buffer-node", StringComparison.Ordinal);
        var path = fixture.Write("swapped-vehicles.yaml", yaml);
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, fixture.At("swapped-vehicles.jsonl"));
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        var assignments = summary.RootElement.GetProperty("executions").EnumerateArray().ToDictionary(
            item => item.GetProperty("orderId").GetString()!, item => item.GetProperty("vehicleId").GetString());
        Assert.Equal("oht-b", assignments["order-a"]);
        Assert.Equal("oht-a", assignments["order-b"]);
    }

    [Fact]
    public async Task ANewStockerSlotAdmitsTheIncomingOrderWithoutDisturbingTheIncumbent()
    {
        using var fixture = new IntegrationFixture();
        var yaml = File.ReadAllText(ScenarioPath("stocker_full")).ReplaceLineEndings("\n");
        yaml = yaml[..yaml.IndexOf("  - id: relief-input", StringComparison.Ordinal)];
        var endpoint = yaml.IndexOf("  - kind: BufferSlot\n", StringComparison.Ordinal);
        yaml = yaml.Insert(endpoint, "  - kind: StockerSlot\n    owner: stock\n    slot: 2\n    node: stock-node\n")
            .Replace("\"destination\":{\"kind\":\"StockerSlot\",\"owner\":\"stock\",\"slot\":1}",
                "\"destination\":{\"kind\":\"StockerSlot\",\"owner\":\"stock\",\"slot\":2}", StringComparison.Ordinal);
        var path = fixture.Write("expanded-stocker.yaml", yaml);
        var journal = fixture.At("expanded-stocker.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, journal);
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal(0, summary.RootElement.GetProperty("metrics").GetProperty("stockerFullWaitMicroseconds").GetInt64());
        var moves = JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts)
            .Where(fact => fact.Type == MaterialModule.CarrierMovedFact).ToArray();
        Assert.Equal(2, moves.Length);
        Assert.All(moves, fact =>
            Assert.Equal("inbound", fact.Payload.GetProperty("carrier").GetProperty("value").GetString()));
        Assert.Equal(2, moves[1].Payload.GetProperty("to").GetProperty("slot").GetInt32());
    }

    [Fact]
    public async Task RaisingAnOrderPriorityChangesTheSharedZoneWinner()
    {
        using var fixture = new IntegrationFixture();
        var yaml = File.ReadAllText(ScenarioPath("zone_contention"))
            .Replace("\"priority\":4", "\"priority\":12", StringComparison.Ordinal);
        var path = fixture.Write("increased-priority.yaml", yaml);
        var journal = fixture.At("increased-priority.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, journal);
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        var movements = JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts)
            .Where(fact => fact.Type == FleetModule.SegmentEnteredFact)
            .Select(fact => fact.Payload.GetProperty("vehicle").GetProperty("id").GetString()).ToArray();
        Assert.Equal(new[] { "oht-b", "oht-a" }, movements);
    }

    private static SortedDictionary<string, long> FinishTimes(JsonDocument result) =>
        new(result.RootElement.GetProperty("orders").EnumerateArray().ToDictionary(
            order => order.GetProperty("orderId").GetString()!,
            order => order.GetProperty("finishedAtMicroseconds").GetInt64()), StringComparer.Ordinal);

    private static JsonDocument ReadReport(string directory, string fileName) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, fileName)));

    private static string ScenarioPath(string scenario) =>
        Path.Combine(IntegrationFixture.RepositoryRoot, "configs", "scenarios", $"gate3a_{scenario}.yaml");
}
