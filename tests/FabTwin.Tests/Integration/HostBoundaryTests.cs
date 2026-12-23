using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class HostBoundaryTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    public async Task LostCompletionRequiresTerminalReadback(long deadline)
    {
        using var fixture = new IntegrationFixture();
        var facts = await Run(fixture, new(new(1), new(20), true)
        {
            Faults = new($"cj/{VisitId}", CompletionDeadline: new(deadline))
        });
        var decisions = Recoveries(facts);
        Assert.Equal(RecoveryDecision.Reconciled, decisions.Last().Decision);
        Assert.True(decisions.Last().At >= facts.Last(f => f.Type == EquipmentFacts.ProcessingCompleted).OccurredAt);
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
        Assert.Equal(2, facts.Count(f => f.Type == EquipmentFacts.ProcessingCompleted));
    }
    [Fact]
    public void ProductionPlanningDoesNotDependOnThePrivateDeviceLedger()
    {
        var root = Path.Combine(IntegrationFixture.RepositoryRoot, "src");
        var sources = Directory.EnumerateFiles(Path.Combine(root, "FabTwin.Cim", "Mes"), "*.cs")
            .Append(Path.Combine(root, "FabTwin.Cli", "Gate3bDispatchResources.cs"));
        foreach (var file in sources)
        {
            var source = File.ReadAllText(file);
            Assert.DoesNotContain("EquipmentJobs", source);
            Assert.DoesNotContain("device-jobs/", source);
            Assert.DoesNotContain("ReadJobs(", source);
        }
    }

    [Theory]
    [InlineData(VisitState.CreatingProcessJob)]
    [InlineData(VisitState.CreatingControlJob)]
    [InlineData(VisitState.StartingJob)]
    public async Task LostJobRepliesAreQueriedWithoutResendingTheOriginalOperation(VisitState step)
    {
        using var fixture = new IntegrationFixture();
        var request = $"host/{VisitId}/{step}";
        var facts = await Run(fixture, new(new(1), new(20), true, request));
        Assert.Single(facts, f => f.Type == "HostRequestTimedOut");
        Assert.Single(facts, f => f.Type == "HostRequestSent" &&
            CanonicalJson.Deserialize<HostTransaction>(f.Payload).Request.RequestId == request);
        var decisions = Recoveries(facts);
        Assert.Equal([RecoveryDecision.QuerySent, RecoveryDecision.Reconciled], decisions.Select(x => x.Decision).ToArray());
        Assert.All(decisions, d => Assert.Equal(request, d.OriginalId));
        Assert.Equal(2, facts.Count(f => f.Type == "DeviceJobCreated"));
        Assert.Equal(2, facts.Count(f => f.Type == EquipmentFacts.ProcessingCompleted));
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task QueryTimeoutPreservesPhysicalProcessingButPreventsSettlement()
    {
        using var fixture = new IntegrationFixture();
        var facts = await Run(fixture, new(new(1), new(20), false, $"host/{VisitId}/StartingJob")
        {
            Faults = new(DropQueryResponses: true)
        }, 4);
        Assert.Equal(RecoveryDecision.ManualDisposition, Recoveries(facts).Last().Decision);
        Assert.Equal(2, facts.Count(f => f.Type == EquipmentFacts.ProcessingCompleted));
        Assert.DoesNotContain(facts, f => f.Type == MesModule.VisitCompletedFact);
        Assert.Contains(facts, f => f.Type == MesModule.ProductionHeldFact);
    }

    [Fact]
    public async Task LateStartResponseCannotOverwriteTheReconciliationOrReissueStart()
    {
        using var fixture = new IntegrationFixture();
        var request = $"host/{VisitId}/StartingJob";
        var facts = await Run(fixture, new(new(1), new(20), false)
        {
            Faults = new(DelayResponseFor: request, ResponseDelay: new(60))
        });
        Assert.Equal(RecoveryDecision.Reconciled, Recoveries(facts).Last().Decision);
        Assert.DoesNotContain(facts, f => f.Type == "HostResponseReceived" &&
            CanonicalJson.Deserialize<HostTransaction>(f.Payload).Request.RequestId == request);
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task ForgedCompletionSourceCannotPassIndependentAudit()
    {
        using var fixture = new IntegrationFixture();
        await Run(fixture, new(new(1), new(20), false));
        var original = JsonlJournal.Read(fixture.At("injection.jsonl"));
        var path = fixture.At("forged.jsonl");
        var target = Assert.Single(original.Entries.SelectMany(e => e.Record.Facts), f =>
            f.Type == "HostReportReceived" && CanonicalJson.Deserialize<EquipmentNotification>(f.Payload).Job?.Status == ControlJobStatus.Completed);
        var report = CanonicalJson.Deserialize<EquipmentNotification>(target.Payload);
        var job = report.Job!;
        var forged = report with { Job = job with { Source = job.Source! with { StartedBy = "unrelated" } } };
        var changed = target with { Payload = CanonicalJson.Deserialize<System.Text.Json.JsonElement>(CanonicalJson.Serialize(forged)) };
        using (var journal = JsonlJournal.Create(path, original.Manifest))
        {
            foreach (var entry in original.Entries)
                journal.Append(entry.Record with { Facts = [.. entry.Record.Facts.Select(f => f.Id == target.Id ? changed : f)] });
        }
        var invalid = await IntegrationFixture.RunAsync("gate3b-replay", path, "--report-dir", fixture.At("report"));
        Assert.Equal(1, invalid.ExitCode);
        Assert.Contains("without a matching device source", File.ReadAllText(fixture.At("report/invariants-report.json")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CompletionRequiresReceivedReportOrSuccessfulReadback(bool lost, bool query)
    {
        using var fixture = new IntegrationFixture();
        var facts = await Run(fixture, new(new(1), new(20), false)
        {
            Faults = new(lost ? $"cj/{VisitId}" : null, new(17), query ? new(50) : null)
        }, lost && !query ? 4 : 0);
        var completed = Assert.Single(facts, f => f.Type == "DeviceJobChanged" &&
            CanonicalJson.Deserialize<EquipmentJobs>(f.Payload).ControlJobs.Any(j => j.Status == ControlJobStatus.Completed));
        var reports = facts.Where(f => f.Type == "HostReportReceived" &&
            CanonicalJson.Deserialize<EquipmentNotification>(f.Payload).Job?.Status == ControlJobStatus.Completed).ToArray();
        if (lost)
            Assert.Empty(reports);
        if (lost && !query)
        {
            Assert.DoesNotContain(facts, f => f.Type == MesModule.VisitCompletedFact);
            Assert.DoesNotContain(facts, f => IsRevoke(f));
            return;
        }
        var revoke = Assert.Single(facts, IsRevoke);
        Assert.True(revoke.OccurredAt > completed.OccurredAt);
        if (query)
            Assert.Equal(RecoveryDecision.Reconciled, Recoveries(facts).Last().Decision);
        else
            Assert.Equal(completed.OccurredAt + new SimDuration(17), Assert.Single(reports).OccurredAt);
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
    }

    private static bool IsRevoke(Fact f) => f.Type == "HostRequestSent" &&
        CanonicalJson.Deserialize<HostTransaction>(f.Payload).Request.RequestId.EndsWith("/RevokingAccess", StringComparison.Ordinal);

    private static Reconciliation[] Recoveries(Fact[] facts) => facts.Where(f => f.Type == "HostJobReconciliation")
        .Select(f => CanonicalJson.Deserialize<Reconciliation>(f.Payload)).ToArray();

    private static readonly string Scenario = Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3b_single_lot.yaml");
    private static readonly string VisitId = MesModule.VisitIdentity(
        Assert.Single(Cli.Configuration.Gate3bScenarioConfiguration.Load(Scenario).Lots), 0, 1);

    [Fact]
    public async Task LostFirstQueryUsesFreshIdAndLateReportCannotSettleTwice()
    {
        using var fixture = new IntegrationFixture();
        var facts = await Run(fixture, new(new(1), new(20), true, $"check/host/{VisitId}/StartingJob/1")
        {
            Faults = new(CompletionDelay: new(80), CompletionDeadline: new(10))
        });
        var checks = Recoveries(facts);
        Assert.Contains(checks, r => r is { Decision: RecoveryDecision.Monitoring, Monitor.Number: 1, Monitor.LastState: null });
        Assert.Contains(checks, r => r is { Decision: RecoveryDecision.Reconciled, Monitor.Number: > 1 });
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
        Assert.Single(facts, IsRevoke);
    }

    [Fact]
    public void DrainedProcessingWithoutEvidenceIsAStall()
    {
        var lot = Assert.Single(Cli.Configuration.Gate3bScenarioConfiguration.Load(Scenario).Lots);
        var mes = new MesState([], [new(lot, new(CarrierLocationKind.LoadPort, "test", 1),
            LotState.InProduction, 1, CurrentVisitId: VisitId)])
        {
            Visits = [new(VisitId, lot.Id, 1, "etch", 0, 1, default, VisitState.Processing, 1, HostRequestId: "start")]
        };
        var issue = Assert.Single(Cli.ProductionLiveness.Stalls(mes));
        Assert.Contains("INV-R16", issue);
        Assert.Contains("INV-R18", issue);
        Assert.Contains("INV-R22", issue);
    }

    [Fact]
    public async Task ExhaustedQueriesLeaveAnOwnedHold()
    {
        using var fixture = new IntegrationFixture();
        var facts = await Run(fixture, new(new(1), new(20), false)
        {
            Faults = new($"cj/{VisitId}", CompletionDeadline: new(10), DropQueryResponses: true)
                { Monitoring = new(new(3), 2, new(60)) }
        }, 4);
        var item = CanonicalJson.Deserialize<RecoveryCase>(Assert.Single(facts, f => f.Type == "RecoveryCaseOpened").Payload);
        Assert.Equal(CaseStatus.AwaitingDisposition, item.Status);
        Assert.Equal(VisitId, item.VisitId);
        Assert.Equal(2, Recoveries(facts).Count(r => r.Decision == RecoveryDecision.QuerySent));
        Assert.Single(facts, f => f.Type == MesModule.ProductionHeldFact);
        Assert.DoesNotContain(facts, IsRevoke);
    }

    [Fact]
    public async Task AuthorizedQueryTimeoutRequiresFreshDisposition()
    {
        using var fixture = new IntegrationFixture();
        var facts = await Run(fixture, new(new(1), new(20), false)
        {
            Faults = new($"cj/{VisitId}", CompletionDeadline: new(10), DropQueryResponses: true)
                { Monitoring = new(new(3), 1, new(60)) }
        }, 4, $$"""
            commands:
              - id: review
                atMicroseconds: 130
                phase: domain
                type: mes.authorize-recovery
                target: cim/mes
                payload: {"caseId":"recovery/{{VisitId}}","operator":"shift-a","expectedVersion":1,"reason":"Query"}
            """);
        var changes = facts.Where(f => f.Type == "RecoveryCaseChanged")
            .Select(f => CanonicalJson.Deserialize<RecoveryCase>(f.Payload)).ToArray();
        Assert.Collection(changes, c => Assert.Equal(CaseStatus.Verifying, c.Status), c =>
        {
            Assert.Equal(CaseStatus.AwaitingDisposition, c.Status);
            Assert.Equal(3, c.Version);
        });
        Assert.DoesNotContain(facts, f => f.Type is "RecoveryCaseClosed" or MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task ApprovalProbesOnceAndPreservesEveryCheckpoint()
    {
        using var fixture = new IntegrationFixture();
        var link = new EapLink(new(1), new(20), false, $"host/{VisitId}/StartingJob")
        {
            Faults = new($"cj/{VisitId}", CompletionDeadline: new(10))
                { Monitoring = new(new(3), 2, new(60)) }
        };
        var commands = "commands:";
        foreach (var (id, time, version) in new[] { ("stale", 120, 0), ("valid", 130, 1), ("duplicate", 131, 1) })
            commands += $$"""

                  - id: {{id}}
                    atMicroseconds: {{time}}
                    phase: domain
                    type: mes.authorize-recovery
                    target: cim/mes
                    payload: {"caseId":"recovery/{{VisitId}}","operator":"shift-a","expectedVersion":{{version}},"reason":"Check original job"}
                """;
        var facts = await Run(fixture, link, commands: commands);
        var refused = JsonlJournal.Read(fixture.At("injection.jsonl")).Entries
            .Where(e => e.Record.Outcome == CommitOutcome.Rejected && e.Record.Trigger?.Command.Type == MesCommands.Authorize)
            .Select(e => e.Record.Now.Microseconds).ToArray();
        Assert.Equal(new long[] { 120, 131 }, refused);
        Assert.Single(facts, f => f.Type == "RecoveryCaseClosed");
        Assert.Single(facts, f => f.Type == MesModule.VisitCompletedFact);
        Assert.Single(facts, f => f.Type == "HostRequestSent" &&
            CanonicalJson.Deserialize<HostTransaction>(f.Payload).Request.RequestId.StartsWith("disposition/", StringComparison.Ordinal));
        var scenario = Cli.Configuration.Gate3bScenarioConfiguration.Load(fixture.At("injection.yaml"));
        var full = fixture.At("whole.jsonl");
        var checkpoints = new List<(string Journal, string Snapshot)>();
        var marks = new HashSet<string> { "start", "query", "running", "timeout", "RecoveryCaseOpened", "RecoveryCaseChanged", "done" };
        using (var session = Cli.ProductionSessions.Create(scenario, full))
        {
            while (session.RunNext() is { } batch)
            {
                foreach (var fact in batch.Facts)
                {
                    var mark = fact.Type switch
                    {
                        "HostRequestSent" => CanonicalJson.Deserialize<HostTransaction>(fact.Payload).Request.Service switch
                        {
                            EquipmentServices.StartControlJob => "start",
                            EquipmentServices.ReadControlJob => "query",
                            _ => ""
                        },
                        "HostRequestTimedOut" => "timeout",
                        "HostJobReconciliation" when CanonicalJson.Deserialize<Reconciliation>(fact.Payload).Decision == RecoveryDecision.Monitoring => "running",
                        "DeviceJobChanged" when CanonicalJson.Deserialize<EquipmentJobs>(fact.Payload).ControlJobs.Any(j => j.Status == ControlJobStatus.Completed) => "done",
                        _ => fact.Type
                    };
                    if (!marks.Remove(mark)) continue;
                    var snapshot = fixture.At(mark + ".snapshot");
                    var journal = fixture.At(mark + ".jsonl");
                    session.Save(snapshot);
                    File.Copy(full, journal);
                    checkpoints.Add((journal, snapshot));
                }
            }
            session.Resume();
        }
        Assert.Empty(marks);
        foreach (var pair in checkpoints)
        {
            using (var restored = Cli.ProductionSessions.Restore(scenario, pair.Journal, pair.Snapshot))
                restored.Resume();
            Assert.Equal(File.ReadAllBytes(full), File.ReadAllBytes(pair.Journal));
        }
    }

    [Fact]
    public async Task RetriedTerminalJobAfterSettlementCannotDuplicateAnyManufacturingEffect()
    {
        using var fixture = new IntegrationFixture();
        var facts = await Run(fixture, new(new(1), new(20), true)
        {
            Faults = new(CompletionDelay:new(80),CompletionDeadline:new(10)) { RetransmitCompletionAfter = new(140) }
        });
        var reports = facts.Where(f => f.Type == "HostReportReceived")
            .Select(f => (Fact:f, Message:CanonicalJson.Deserialize<EquipmentNotification>(f.Payload)))
            .Where(r=>r.Message.Job?.Status == ControlJobStatus.Completed).ToArray();
        Assert.Equal(2, reports.Length);
        Assert.NotEqual(reports[0].Message.MessageId, reports[1].Message.MessageId);
        Assert.Equal(CanonicalJson.Hash(reports[0].Message.Job!), CanonicalJson.Hash(reports[1].Message.Job!));
        var process = Assert.Single(reports[1].Message.Job!.ProcessJobs);
        Assert.Equal(ProcessJobStatus.Completed, process.Status);
        Assert.Equal(2, process.Processed.Distinct().Count());
        Assert.Equal(2, process.ProcessingRuns!.Value.Distinct().Count());
        var closed = Assert.Single(facts, f=>f.Type==MesModule.VisitCompletedFact);
        Assert.True(reports[1].Fact.OccurredAt > closed.OccurredAt);
        Assert.Equal(2, facts.Count(f=>f.Type==EquipmentFacts.ProcessingCompleted));
        Assert.Single(facts, IsRevoke);
        Assert.DoesNotContain(facts, f=>f.OccurredAt > closed.OccurredAt &&
            f.Module is "mes" or "material" or "mcs" or "equipment");
        var deliveries = JsonlJournal.Read(fixture.At("injection.jsonl")).Entries
            .Select(x=>x.Record.Trigger?.Command).Where(c=>c?.Type=="eap.report" &&
                CanonicalJson.Deserialize<EquipmentNotification>(c.Payload).Job?.Status==ControlJobStatus.Completed).ToArray();
        Assert.Equal(3, deliveries.Length);
    }

    private static async Task<Fact[]> Run(IntegrationFixture fixture, EapLink link, int expected = 0, string commands = "commands: []")
    {
        var config = File.ReadAllLines(Scenario);
        var index = Array.FindIndex(config, line => line.StartsWith("  - definition:", StringComparison.Ordinal));
        config[index] = "  - definition: " + System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(link));
        var path = fixture.Write("injection.yaml", string.Join(Environment.NewLine, config).Replace("commands: []", commands, StringComparison.Ordinal));
        var journal = fixture.At("injection.jsonl");
        var result = await IntegrationFixture.RunAsync("gate3b-run", path, journal);
        Assert.True(result.ExitCode == expected, result.StandardError + result.StandardOutput[..Math.Min(result.StandardOutput.Length, 300)]);
        Assert.Equal(result, await IntegrationFixture.RunAsync("gate3b-replay", journal));
        return JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts).ToArray();
    }
}
