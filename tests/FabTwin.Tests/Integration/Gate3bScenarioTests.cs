using System.Text.Json;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Equipment;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3bScenarioTests
{
    [Theory]
    [InlineData("single_lot", "completed", 1)]
    [InlineData("reentrant_lot", "completed", 2)]
    [InlineData("fifo_contention", "completed", 2)]
    [InlineData("equipment_qualification", "completed", 1)]
    [InlineData("transport_backpressure", "completed", 1)]
    [InlineData("equipment_fault", "recoveryRequired", 0)]
    [InlineData("stale_events", "completed", 1)]
    [InlineData("same_time_shutdown", "waitingForExternalInput", 0)]
    [InlineData("blocked_production", "blocked", 0)]
    public async Task SmallProductionScenariosHaveExpectedCommittedOutcome(string scenario, string expected, int visits)
    {
        using var fixture = new IntegrationFixture();
        var journal = fixture.At("small-scenario.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", PathOf(scenario), journal);
        AssertExitCode(run, expected == "completed" ? 0 : 4);
        var replay = await IntegrationFixture.RunAsync("gate3b-replay", journal);
        Assert.Equal(run, replay);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal(expected, summary.RootElement.GetProperty("status").GetString());
        var batches = JsonlJournal.Read(journal).Entries.Select(entry => entry.Record.Facts).ToArray();
        var facts = batches.SelectMany(batch => batch).ToArray();
        Assert.Equal(visits, facts.Count(fact => fact.Type == MesModule.VisitCompletedFact));
        if (visits == 0)
            Assert.DoesNotContain(facts, fact => fact.Type == MesModule.LotCompletedFact);

        switch (scenario)
        {
            case "reentrant_lot":
                var history = ReadVisits(summary);
                Assert.Equal(new[] { "etch-first", "etch-return" }, history.Select(visit => visit.OperationId));
                Assert.Equal(history[0].Equipment, history[1].Equipment);
                Assert.NotEqual(history[0].Id, history[1].Id);
                break;
            case "fifo_contention":
                var decisions = summary.RootElement.GetProperty("dispatchDecisions").EnumerateArray().ToArray();
                Assert.Equal(new[] { "lot-a", "lot-b" }, decisions.Select(decision =>
                    decision.GetProperty("selected").GetProperty("lotId").GetString()));
                break;
            case "equipment_qualification":
                Assert.Equal("etch-b", Assert.Single(ReadVisits(summary)).Equipment?.Value);
                Assert.Contains("recipe-unqualified", summary.RootElement.GetProperty("dispatchDecisions").GetRawText(),
                    StringComparison.Ordinal);
                break;
            case "transport_backpressure":
                Assert.Contains(facts.Where(fact => fact.Type == McsModule.ProgressedFact)
                    .Select(fact => CanonicalJson.Deserialize<TransportOrder>(fact.Payload)), order =>
                    order.OrderId.EndsWith("/out", StringComparison.Ordinal) &&
                    order.Status == TransportOrderStatus.WaitingForResources && order.LastProgress?.Reason == "destination-occupied");
                break;
            case "equipment_fault":
                var started = Assert.Single(facts, fact => fact.Type == EquipmentFacts.ProcessingStarted);
                var faultBatch = Assert.Single(batches, batch => batch.Any(fact => fact.Type == EquipmentFacts.ChamberFaultRaised));
                var paused = Assert.Single(faultBatch, fact => fact.Type == EquipmentFacts.WorkPaused);
                var active = CanonicalJson.Deserialize<ChamberChanged>(started.Payload).Chamber.Work;
                var interrupted = CanonicalJson.Deserialize<ChamberChanged>(paused.Payload).Chamber;
                Assert.NotNull(active);
                Assert.Equal(ChamberProcessing.Paused, interrupted.Processing);
                Assert.True(interrupted.Work?.IsPaused);
                Assert.Equal(active.OperationId, interrupted.Work!.OperationId);
                Assert.DoesNotContain(facts, fact => fact.Type == EquipmentFacts.ProcessingCompleted);
                Assert.Equal(VisitState.Processing, Assert.Single(ReadVisits(summary)).Status);
                break;
            case "stale_events":
                Assert.True(summary.RootElement.GetProperty("rejectedCommands").GetInt64() > 0);
                Assert.Single(facts, fact => fact.Type == EquipmentFacts.ProcessingCompleted);
                break;
            case "same_time_shutdown":
                Assert.DoesNotContain(facts, fact => fact.Type == EquipmentFacts.ProcessingStarted);
                var stop = Assert.Single(facts, fact => fact.Type == EquipmentFacts.EquipmentFaultChanged);
                var arrival = Assert.Single(facts, fact => fact.Type == McsModule.ProgressedFact &&
                    CanonicalJson.Deserialize<TransportOrder>(fact.Payload).Status == TransportOrderStatus.Completed);
                Assert.Equal(stop.OccurredAt, arrival.OccurredAt);
                Assert.Equal(VisitState.Held, Assert.Single(ReadVisits(summary)).Status);
                break;
            case "blocked_production":
                Assert.Contains("no-equipment-in-group", summary.RootElement.GetProperty("dispatchWaits").GetRawText(),
                    StringComparison.Ordinal);
                Assert.DoesNotContain(facts, fact => fact.Type == EquipmentFacts.ProcessingStarted);
                break;
        }
    }

    [Fact]
    public async Task SixLotsExecuteTwoFullTwelveStepReentrantRoutesWithDistinctPhysicalWaferRuns()
    {
        using var fixture = new IntegrationFixture();
        var scenario = PathOf("reentrant_fab_quick");
        var config = Gate3bScenarioConfiguration.Load(scenario);
        var journal = fixture.At("six-lot.jsonl");
        var run = await IntegrationFixture.RunAsync(TimeSpan.FromMinutes(10), "gate3b-run", scenario, journal);
        AssertExitCode(run, 0);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("completed", summary.RootElement.GetProperty("status").GetString());
        Assert.Equal(6, summary.RootElement.GetProperty("lotCount").GetInt32());
        Assert.Equal(12, summary.RootElement.GetProperty("waferCount").GetInt32());
        Assert.Equal(6, summary.RootElement.GetProperty("carrierCount").GetInt32());
        var visits = ReadVisits(summary);
        Assert.Equal(72, visits.Length);
        Assert.Equal(visits.Length, visits.Select(visit => visit.Id).Distinct(StringComparer.Ordinal).Count());
        foreach (var lot in config.Lots)
        {
            var route = Assert.Single(config.Mes.Routes, route => route.Id == lot.RouteId && route.Revision == lot.RouteRevision);
            var schedule = visits.Where(visit => visit.LotId == lot.Id).OrderBy(visit => visit.Index).ToArray();
            Assert.Equal(Enumerable.Range(0, 12), schedule.Select(visit => visit.Index));
            Assert.Equal(route.Operations.Select(operation => operation.Id), schedule.Select(visit => visit.OperationId));
            Assert.All(schedule, visit =>
            {
                Assert.Equal(VisitState.Completed, visit.Status);
                Assert.NotNull(visit.Completion);
                Assert.Equal(lot.Carrier, visit.Completion!.Carrier);
                Assert.Equal(lot.Wafers.ToArray(), visit.Completion.ProcessedWafers.ToArray());
                Assert.Equal(2, visit.Completion.ProcessingRuns.Length);
                Assert.Equal(2, visit.TransportHistory.Length);
            });
        }
        var runIds = visits.SelectMany(visit => visit.Completion!.ProcessingRuns).ToArray();
        Assert.Equal(144, runIds.Length);
        Assert.Equal(runIds.Length, runIds.Distinct(StringComparer.Ordinal).Count());
    }

    private static OperationVisit[] ReadVisits(JsonDocument summary) => summary.RootElement.GetProperty("visits").EnumerateArray()
        .Select(value => CanonicalJson.Deserialize<OperationVisit>(value)).ToArray();

    private static void AssertExitCode(ProcessResult result, int expected)
    {
        var detail = result.StandardError + result.StandardOutput;
        Assert.True(result.ExitCode == expected, $"Expected CLI exit {expected}, observed {result.ExitCode}. " +
            detail[..Math.Min(detail.Length, 1600)]);
    }

    private static string PathOf(string scenario) =>
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", $"gate3b_{scenario}.yaml");
}
