using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3bAuditTests
{
    [Fact]
    public async Task AuditRejectsSettlementOnAnExecutionAbsentFromTheValidCommitHistory()
    {
        using var fixture = new IntegrationFixture();
        var scenario = Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3b_single_lot.yaml");
        var originalPath = fixture.At("original.jsonl");
        (await IntegrationFixture.RunAsync("gate3b-run", scenario, originalPath)).AssertSuccess();
        var original = JsonlJournal.Read(originalPath);
        var invalidPath = fixture.At("wrong-outbound-execution.jsonl");
        var settlement = Assert.Single(original.Entries.SelectMany(entry => entry.Record.Facts),
            fact => fact.Type == MesModule.VisitCompletedFact);
        var visit = CanonicalJson.Deserialize<OperationVisit>(settlement.Payload);
        var proof = visit.Completion! with { OutboundExecutionId = "missing-outbound-execution" };
        var corrupted = settlement with
        {
            Payload = CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(visit with { Completion = proof }))
        };

        using (var rewritten = JsonlJournal.Create(invalidPath, original.Manifest))
        {
            foreach (var entry in original.Entries)
            {
                var record = entry.Record;
                rewritten.Append(record.CommitSequence == settlement.Id.CommitSequence
                    ? record with { Facts = [.. record.Facts.Select(fact => fact.Id == settlement.Id ? corrupted : fact)] }
                    : record);
            }
        }

        Assert.Equal(original.Position.CommitSequence, JsonlJournal.Read(invalidPath).Position.CommitSequence);
        var reports = fixture.At("audit");
        var replay = await IntegrationFixture.RunAsync("gate3b-replay", invalidPath, "--report-dir", reports);
        Assert.Equal(1, replay.ExitCode);
        using var result = JsonDocument.Parse(replay.StandardOutput);
        Assert.Equal("fatalError", result.RootElement.GetProperty("status").GetString());
        using var invariants = JsonDocument.Parse(File.ReadAllText(Path.Combine(reports, "invariants-report.json")));
        Assert.False(invariants.RootElement.GetProperty("passed").GetBoolean());
        var violation = Assert.Single(invariants.RootElement.GetProperty("violations").EnumerateArray());
        Assert.Equal(settlement.Id.CommitSequence, violation.GetProperty("commitSequence").GetInt64());
        Assert.Contains(violation.GetProperty("issues").EnumerateArray(),
            issue => issue.GetString()!.Contains("confirmed custody", StringComparison.Ordinal));
    }
}
