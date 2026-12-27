using System.Text.Json;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class RunnerTests
{
    [Fact]
    public async Task IndependentProcessesAndTelemetry_ProduceAnIdenticalJournalAndState()
    {
        using var fixture = new IntegrationFixture();
        var scenario = fixture.Write("scenario.yaml", IntegrationFixture.Scenario);
        var first = fixture.At("first.jsonl");
        var second = fixture.At("second.jsonl");
        var telemetry = fixture.At("telemetry.jsonl");

        var results = await Task.WhenAll(
            IntegrationFixture.RunAsync("run", scenario, first),
            IntegrationFixture.RunAsync("run", scenario, second),
            IntegrationFixture.RunAsync("run", scenario, telemetry, "--telemetry"));

        Assert.All(results, result => result.AssertSuccess());
        Assert.NotEmpty(results[2].StandardError);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(telemetry));

        var expected = ReadSummary(results[0]);
        Assert.Equal(12L, expected.NowMicroseconds);
        Assert.Equal(1, expected.PendingCount);
        Assert.Equal(expected, ReadSummary(results[1]));
        Assert.Equal(expected, ReadSummary(results[2]));

        var read = JsonlJournal.Read(first);
        Assert.False(read.HasIncompleteTail);
        Assert.Equal(expected.CommitSequence, read.Position.CommitSequence);
        Assert.Equal(expected.JournalHash, read.Position.Hash);
        Assert.Contains(read.Entries, entry => entry.Record.Facts.Length > 0);
        var executed = read.Entries.Select(entry => entry.Record.Trigger)
            .OfType<FabTwin.Contracts.ScheduledCommand>().ToArray();
        Assert.Equal(new[] { "complete-first", "availability", "domain-first" },
            executed.Take(3).Select(command => command.Command.CommandId));
        Assert.Equal(executed[2].EventId, executed[3].Command.CausationId);
        Assert.Equal(4L, executed[3].Key.Time.Microseconds);
        Assert.Equal("later", executed[^1].Command.CommandId);
        var bytes = File.ReadAllBytes(first);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        Assert.Equal((byte)'\n', bytes[^1]);

        var replay = await IntegrationFixture.RunAsync("replay", first);
        Assert.Equal(expected, ReadSummary(replay));
        var verify = await IntegrationFixture.RunAsync("verify", scenario, first);
        verify.AssertSuccess();
    }

    [Fact]
    public async Task Resume_IgnoresUnterminatedTailAndMatchesTheUninterruptedRun()
    {
        using var fixture = new IntegrationFixture();
        var scenario = fixture.Write("scenario.yaml", IntegrationFixture.Scenario);
        var uninterrupted = fixture.At("uninterrupted.jsonl");
        var resumed = fixture.At("resumed.jsonl");
        var snapshot = fixture.At("at-four.snapshot.json");

        var fullResult = await IntegrationFixture.RunAsync("run", scenario, uninterrupted);
        var expected = ReadSummary(fullResult);

        var firstHalf = await IntegrationFixture.RunAsync("run", scenario, resumed, "--until", "4", "--snapshot", snapshot);
        var checkpointSummary = ReadSummary(firstHalf);
        var stored = new JsonSnapshotStore(snapshot).Load();
        Assert.Equal(4L, checkpointSummary.NowMicroseconds);
        Assert.Equal(2, checkpointSummary.PendingCount);
        Assert.Equal(checkpointSummary.CommitSequence, stored.Checkpoint.CommitSequence);
        Assert.Equal(JsonlJournal.Read(resumed).Position, stored.Position);

        await File.AppendAllTextAsync(resumed, "{\"incomplete\":");
        var interrupted = JsonlJournal.Read(resumed);
        Assert.True(interrupted.HasIncompleteTail);
        Assert.Equal(stored.Position, interrupted.Position);

        foreach (var command in new[] { new[] { "replay", resumed }, new[] { "verify", scenario, resumed } })
        {
            var rejected = await IntegrationFixture.RunAsync(command);
            Assert.NotEqual(0, rejected.ExitCode);
            Assert.Contains("incomplete tail", rejected.StandardError);
        }
        var secondHalf = await IntegrationFixture.RunAsync("resume", scenario, resumed, snapshot, "--telemetry");

        Assert.Equal(expected, ReadSummary(secondHalf));
        Assert.Equal(File.ReadAllBytes(uninterrupted), File.ReadAllBytes(resumed));
        Assert.False(JsonlJournal.Read(resumed).HasIncompleteTail);
    }

    [Fact]
    public async Task Resume_RejectsCheckpointOutsideTheJournalPrefix()
    {
        using var fixture = new IntegrationFixture();
        var scenario = fixture.Write("scenario.yaml", IntegrationFixture.Scenario);
        var shorter = fixture.At("shorter.jsonl");
        var longer = fixture.At("longer.jsonl");
        var futureSnapshot = fixture.At("at-eight.snapshot.json");

        (await IntegrationFixture.RunAsync("run", scenario, shorter, "--until", "4")).AssertSuccess();
        (await IntegrationFixture.RunAsync("run", scenario, longer, "--until", "8", "--snapshot", futureSnapshot)).AssertSuccess();
        var before = File.ReadAllBytes(shorter);

        var rejected = await IntegrationFixture.RunAsync("resume", scenario, shorter, futureSnapshot);

        Assert.NotEqual(0, rejected.ExitCode);
        Assert.NotEmpty(rejected.StandardError);
        Assert.Equal(before, File.ReadAllBytes(shorter));
    }

    [Fact]
    public async Task Run_RejectsInvalidYamlBeforeCreatingAJournal()
    {
        using var fixture = new IntegrationFixture();
        var scenario = fixture.Write("invalid.yaml", IntegrationFixture.Scenario.Replace("seed: 73", "seed: -1", StringComparison.Ordinal));
        var log = fixture.At("not-created.jsonl");

        var result = await IntegrationFixture.RunAsync("run", scenario, log);

        Assert.NotEqual(0, result.ExitCode);
        Assert.NotEmpty(result.StandardError);
        Assert.False(File.Exists(log));
    }

    [Fact]
    public async Task Run_ConvenienceScenario_ExecutesViaTheCommandLine()
    {
        using var fixture = new IntegrationFixture();
        var example = Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate1.yaml");
        var log = fixture.At("example.jsonl");

        var result = await IntegrationFixture.RunAsync("run", example, log);

        var summary = ReadSummary(result);
        Assert.True(summary.CommitSequence > 0);
        Assert.Contains(JsonlJournal.Read(log).Entries, entry => entry.Record.Facts.Length > 0);
    }

    private static RunSummary ReadSummary(ProcessResult result)
    {
        result.AssertSuccess();
        using var document = JsonDocument.Parse(result.StandardOutput);
        var root = document.RootElement;
        return new RunSummary(
            root.GetProperty("commitSequence").GetInt64(),
            root.GetProperty("nowMicroseconds").GetInt64(),
            root.GetProperty("stateHash").GetString()!,
            root.GetProperty("checkpointHash").GetString()!,
            root.GetProperty("journalHash").GetString()!,
            root.GetProperty("pendingCount").GetInt32());
    }

    private sealed record RunSummary(long CommitSequence, long NowMicroseconds, string StateHash,
        string CheckpointHash, string JournalHash, int PendingCount);
}
