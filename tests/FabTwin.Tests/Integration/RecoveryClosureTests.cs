using System.Text;
using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class RecoveryClosureTests
{
    private const string Visit = "visit/5/lot-a/1/0/1";
    private static string Template => File.ReadAllText(Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios",
        "acceptance", "gate3b_single_lot.yaml"));
    private static string Json<T>(T payload) => Encoding.UTF8.GetString(CanonicalJson.Serialize(payload));

    private static string Command<T>(string id, int at, T payload, string type = MesCommands.Authorize,
        string target = MesModule.StateKey) => $$"""

          - id: {{id}}
            atMicroseconds: {{at}}
            phase: domain
            type: {{type}}
            target: {{target}}
            payload: {{Json(payload)}}
        """;

    private static string Input(EapLink link, string commands = "", bool slow = false)
    {
        var lines = Template.Split('\n');
        lines[Array.FindIndex(lines, row => row.StartsWith("  - definition:", StringComparison.Ordinal))] =
            "  - definition: " + Json(link);
        var yaml = string.Join('\n', lines);
        if (commands.Length > 0) yaml = yaml.Replace("commands: []", "commands:" + commands, StringComparison.Ordinal);
        return slow ? yaml.Replace("untilMicroseconds: 250", "untilMicroseconds: 1200", StringComparison.Ordinal)
            .Replace("\"processingDuration\":{\"microseconds\":10}", "\"processingDuration\":{\"microseconds\":200}", StringComparison.Ordinal) : yaml;
    }

    private static async Task<JsonElement> Run(IntegrationFixture fixture, string yaml, string status, string name = "closure")
    {
        var path = fixture.Write(name + ".yaml", yaml);
        var journal = fixture.At(name + ".jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", path, journal, "--report-dir", fixture.At(name + "-reports"));
        Assert.True(run.ExitCode == (status == "completed" ? 0 : 4), run.StandardError + run.StandardOutput);
        var summary = JsonSerializer.Deserialize<JsonElement>(run.StandardOutput);
        Assert.Equal(status, summary.GetProperty("status").GetString());
        Assert.True(summary.GetProperty("invariantsPassed").GetBoolean());
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3b-replay", journal));
        return summary;
    }

    [Theory]
    [InlineData(VisitState.VerifyingIdentity)]
    [InlineData(VisitState.VerifyingSlots)]
    [InlineData(VisitState.EnablingAccess)]
    [InlineData(VisitState.RevokingAccess)]
    public async Task MissingCarrierReplyNeedsApprovedOriginalReadback(VisitState stage)
    {
        using var fixture = new IntegrationFixture();
        var id = $"recovery/{Visit}/{stage}";
        var approval = new Disposition(id, 1, "shift-a", "Read original port", "QueryOriginalCarrier");
        var link = new EapLink(new(1), new(20), false, $"host/{Visit}/{stage}");
        var yaml = Input(link, Command("authorize", 110, approval) + Command("duplicate", 111, approval));
        var summary = await Run(fixture, yaml, "completed");
        Assert.Equal(2, summary.GetProperty("orders").GetArrayLength());
        var item = CanonicalJson.Deserialize<RecoveryCase>(Assert.Single(summary.GetProperty("recoveryCases").EnumerateArray()));
        Assert.Equal(CaseStatus.Closed, item.Status);
        Assert.Equal(stage, item.InterruptedAt);
        var facts = JsonlJournal.Read(fixture.At("closure.jsonl")).Entries.SelectMany(e => e.Record.Facts).ToArray();
        var request = Assert.Single(facts, f => f.Type == "HostRequestSent" &&
            CanonicalJson.Deserialize<HostTransaction>(f.Payload).Request.Service == EquipmentServices.ReadCarrier);
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
        Assert.True(Assert.Single(facts, f => f.Type == "RecoveryCaseClosed").OccurredAt > request.OccurredAt);
        if (stage != VisitState.RevokingAccess) return;
        var scenario = Gate3bScenarioConfiguration.Load(fixture.At("closure.yaml"));
        var continuous = fixture.At("original.jsonl");
        var restored = fixture.At("restored.jsonl");
        var snapshot = fixture.At("saved.snapshot");
        using (var session = ProductionSessions.Create(scenario, continuous))
        {
            while (session.RunNext() is { } batch)
            {
                if (batch.CommitSequence != request.Id.CommitSequence) continue;
                session.Save(snapshot);
                File.Copy(continuous, restored);
                break;
            }
            session.Resume();
        }
        using (var session = ProductionSessions.Restore(scenario, restored, snapshot)) session.Resume();
        Assert.Equal(File.ReadAllBytes(continuous), File.ReadAllBytes(restored));
    }

    [Fact]
    public async Task UnconfirmedRevocationRetainsPortAndCase()
    {
        using var fixture = new IntegrationFixture();
        var approval = new Disposition($"recovery/{Visit}/RevokingAccess", 1, "shift-a", "Inspect");
        var link = new EapLink(new(1), new(20), false, $"host/{Visit}/RevokingAccess") { Faults = new(DropQueryResponses: true) };
        var summary = await Run(fixture, Input(link, Command("authorize", 110, approval)), "waitingForExternalInput");
        Assert.Single(summary.GetProperty("orders").EnumerateArray());
        var item = CanonicalJson.Deserialize<RecoveryCase>(Assert.Single(summary.GetProperty("recoveryCases").EnumerateArray()));
        Assert.Equal(CaseStatus.AwaitingDisposition, item.Status);
        Assert.Equal(3, item.Version);
    }

    [Theory]
    [InlineData(42, WaferOutcome.Interrupted, WaferOutcome.Unprocessed)]
    [InlineData(47, WaferOutcome.Processed, WaferOutcome.Unprocessed)]
    [InlineData(51, WaferOutcome.Processed, WaferOutcome.Interrupted)]
    public async Task AbortedJobRequiresInspectionAndExplicitTermination(int at, WaferOutcome first, WaferOutcome second)
    {
        using var fixture = new IntegrationFixture();
        var request = new EquipmentRequest("operator-abort", new("etch-a"), EquipmentServices.AbortControlJob,
            JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(new ControlJobRequest("cj/" + Visit))));
        var id = "recovery/" + Visit;
        var commands = Command("abort", at, request, EapModule.Send, EapModule.StateKey) +
            Command("stale", 100, new Disposition(id, 1, "op", "Cannot skip", "ControlledTermination")) +
            Command("inspect", 110, new Disposition(id, 1, "op", "Verify disposition", "MaterialInspection")) +
            Command("finish", 120, new Disposition(id, 2, "op", "Terminate", "ControlledTermination"));
        var summary = await Run(fixture, Input(new(new(1), new(20), false), commands), "failed");
        var item = CanonicalJson.Deserialize<RecoveryCase>(Assert.Single(summary.GetProperty("recoveryCases").EnumerateArray()));
        Assert.Equal(CaseStatus.Closed, item.Status);
        Assert.Equal(3, item.Version);
        Assert.Single(summary.GetProperty("orders").EnumerateArray());
        var inspection = item.Inspection!.Value;
        Assert.Single(inspection, w => w.Outcome == first);
        Assert.Single(inspection, w => w.Outcome == second);
        Assert.All(inspection, w => Assert.NotNull(w.ConfirmedLocation));
        Assert.DoesNotContain(JsonlJournal.Read(fixture.At("closure.jsonl")).Entries.SelectMany(e => e.Record.Facts),
            f => f.Type == MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task EmptyFaultProfileDoesNotArmAnImplicitLongJobDeadline()
    {
        using var fixture = new IntegrationFixture();
        var baseline = new EapLink(new(1), new(20), false);
        var expected = await Run(fixture, Input(baseline, slow: true), "completed", "none");
        var actual = await Run(fixture, Input(baseline with { Faults = new() }, slow: true), "completed", "empty");
        Assert.Equal(expected.GetProperty("visits").GetRawText(), actual.GetProperty("visits").GetRawText());
        Assert.Equal(expected.GetProperty("commitSequence").GetInt64(), actual.GetProperty("commitSequence").GetInt64());
        var shortPolicy = baseline with { CompletionPolicy = new(new(10), new(new(3), 1, new(20))) };
        var held = await Run(fixture, Input(shortPolicy, slow: true), "awaitingDisposition", "short");
        Assert.Single(held.GetProperty("recoveryCases").EnumerateArray());
        var lost = baseline with { CompletionPolicy = new(new(60)), Faults = new(DropCompletionFor: "cj/" + Visit) };
        var completed = await Run(fixture, Input(lost), "completed", "lost");
        Assert.Empty(completed.GetProperty("recoveryCases").EnumerateArray());
    }
}
