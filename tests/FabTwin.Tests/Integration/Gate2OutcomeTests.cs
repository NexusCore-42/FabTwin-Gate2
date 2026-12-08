using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Eap;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate2OutcomeTests
{
    [Theory]
    [InlineData(false, "recoverable", 4, 0)]
    [InlineData(true, "completed", 0, 1)]
    public async Task E84RecoveryHistoryDoesNotOverrideTheCurrentTransferState(
        bool reconcile, string expectedStatus, int expectedExit, int expectedRejections)
    {
        using var fixture = new IntegrationFixture();
        var template = Scenario("gate2_e84_timeout.yaml");
        var delimiter = template.IndexOf("  - id: reconcile", StringComparison.Ordinal);
        var scenario = reconcile
            ? AppendCommands(template, """
                  - id: recover-again
                    atMicroseconds: 30
                    phase: domain
                    type: amhs.recover
                    target: oht-a
                    payload: {"transferId":"t-a","confirmedLocation":{"kind":"LoadPort","owner":"lp-a","slot":1},"timeout":{"microseconds":30}}
                """)
            : template[..delimiter];
        var path = fixture.Write("recovery.yaml", scenario);
        var journal = fixture.At("recovery.jsonl");

        var run = await RunAndReplay(path, journal, expectedExit);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal(expectedStatus, summary.RootElement.GetProperty("status").GetString());
        Assert.Equal(expectedRejections, summary.RootElement.GetProperty("rejectedCommands").GetInt64());
        Assert.Equal(1, summary.RootElement.GetProperty("e84RecoveryEvents").GetInt64());
        Assert.Single(Records(journal).SelectMany(record => record.Facts),
            fact => fact.Type == AmhsModule.RecoveryRequiredFact);
    }

    [FactAttribute]
    public async Task ConfirmedSourceCancellationLeavesTheRunQuiescentAndReportsTheCancellation()
    {
        using var fixture = new IntegrationFixture();
        var template = Scenario("gate2_e84_timeout.yaml")
            .Replace("\"timeout\":{\"microseconds\":16}", "\"timeout\":{\"microseconds\":1}", StringComparison.Ordinal)
            .Replace("\"confirmedLocation\":{\"kind\":\"LoadPort\",\"owner\":\"lp-a\",\"slot\":1}",
                "\"confirmedLocation\":{\"kind\":\"StockerSlot\",\"owner\":\"stocker-a\",\"slot\":1},\"cancelAtSource\":true",
                StringComparison.Ordinal);
        var path = fixture.Write("cancel.yaml", template);
        var journal = fixture.At("cancel.jsonl");

        var run = await RunAndReplay(path, journal, 0);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("completed", summary.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, summary.RootElement.GetProperty("cancelledTransfers").GetInt32());
        Assert.Equal(1, summary.RootElement.GetProperty("e84RecoveryEvents").GetInt64());
        Assert.Equal(0, summary.RootElement.GetProperty("pendingCount").GetInt32());
    }

    [FactAttribute]
    public async Task HistoricalHostTimeoutAndNegativeReplyAreReportedAfterASuccessfulReadback()
    {
        using var fixture = new IntegrationFixture();
        var template = Scenario("gate2_happy_path.yaml");
        template = template[..template.IndexOf("  - id: verify-slots", StringComparison.Ordinal)]
            .Replace("\"duplicateMessages\":true}", "\"duplicateMessages\":true,\"dropResponseFor\":\"verify-id\"}",
                StringComparison.Ordinal);
        var path = fixture.Write("readback.yaml", AppendCommands(template, """
              - id: readback
                atMicroseconds: 31
                phase: domain
                type: eap.send
                target: eap
                payload: {"requestId":"readback","equipment":{"value":"etch-a"},"service":"carrier.read","payload":{"port":{"value":"lp-a"}}}
              - id: wrong-slots
                atMicroseconds: 36
                phase: domain
                type: eap.send
                target: eap
                payload: {"requestId":"wrong-slots","equipment":{"value":"etch-a"},"service":"carrier.verify-slots","payload":{"port":{"value":"lp-a"},"expectedOccupied":[3]}}
            """));
        var journal = fixture.At("readback.jsonl");

        var run = await RunAndReplay(path, journal, 0);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("completed", summary.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, summary.RootElement.GetProperty("hostTimedOutRequests").GetInt64());
        Assert.Equal(1, summary.RootElement.GetProperty("hostRejectedRequests").GetInt64());
        Assert.Equal(0, summary.RootElement.GetProperty("rejectedCommands").GetInt64());

        var readback = HostResults(journal).Single(transaction => transaction.Request.RequestId == "readback");
        Assert.Equal(HostRequestState.Accepted, readback.State);
        Assert.True(readback.Response?.Observation?.Carrier?.CarrierVerified);
    }

    [FactAttribute]
    public async Task AnAcceptedControlJobAbortRetainsTheFailedRunOutcome()
    {
        using var fixture = new IntegrationFixture();
        var template = Scenario("gate2_happy_path.yaml");
        template = template[..template.IndexOf("  - id: start-cj", StringComparison.Ordinal)];
        var path = fixture.Write("abort.yaml", AppendCommands(template, """
              - id: abort
                atMicroseconds: 36
                phase: domain
                type: eap.send
                target: eap
                payload: {"requestId":"abort","equipment":{"value":"etch-a"},"service":"job.control.abort","payload":{"jobId":"cj-1"}}
            """));
        var journal = fixture.At("abort.jsonl");

        var run = await RunAndReplay(path, journal, 4);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("failed", summary.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, summary.RootElement.GetProperty("hostRejectedRequests").GetInt64());
        Assert.Equal(HostRequestState.Accepted,
            HostResults(journal).Single(transaction => transaction.Request.RequestId == "abort").State);
    }

    private static IEnumerable<HostTransaction> HostResults(string path) => Records(path)
        .SelectMany(record => record.Facts)
        .Where(fact => fact.Module == "eap" && fact.Type == "HostResponseReceived")
        .Select(fact => CanonicalJson.Deserialize<HostTransaction>(fact.Payload));

    private static IEnumerable<CommitRecord> Records(string path) =>
        JsonlJournal.Read(path).Entries.Select(entry => entry.Record);

    private static string Scenario(string name) =>
        File.ReadAllText(Path.Combine(IntegrationFixture.RepositoryRoot, "configs", "scenarios", name));

    private static string AppendCommands(string scenario, string commands) => $"{scenario.TrimEnd()}\n{commands}\n";

    private static async Task<ProcessResult> RunAndReplay(string scenario, string journal, int expectedExit)
    {
        var run = await IntegrationFixture.RunAsync("gate2-run", scenario, journal);
        Assert.True(run.ExitCode == expectedExit, $"Expected exit {expectedExit}, got {run.ExitCode}\n{run.StandardError}{run.StandardOutput}");
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate2-replay", journal));
        return run;
    }
}
