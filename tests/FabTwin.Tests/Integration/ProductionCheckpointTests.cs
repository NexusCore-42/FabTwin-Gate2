using System.Security.Cryptography;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class ProductionCheckpointTests
{
    private static Gate3bScenarioConfiguration Load(string name) =>
        Gate3bScenarioConfiguration.Load(Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", name + ".yaml"));

    [Fact]
    public void RestoredExecutionAtProductionBoundariesReproducesEveryJournalByte()
    {
        using var fixture = new IntegrationFixture();
        var scenario = Load("gate3br_minimal");
        var path = fixture.At("full.jsonl");
        var boundaries = new HashSet<string>(StringComparer.Ordinal)
        {
            "LotReleased", "DispatchDecisionCommitted", "FleetHandoffStarted", "FleetSegmentEntered",
            "FleetCarrierPickedUp", "DeviceJobCreated", "DeviceJobChanged", "RobotWaferTransferStarted",
            "RobotWaferTransferCompleted", "ProcessingStarted"
        };
        var saved = new List<(string Journal, string Snapshot, JournalPosition Position)>();
        SimulationCheckpoint final;
        using (var run = ProductionSessions.Create(scenario, path))
        {
            var requests = 0;
            var movements = 0;
            while (run.RunNext() is { } record)
            {
                var save = false;
                foreach (var fact in record.Facts)
                {
                    if (boundaries.Remove(fact.Type) ||
                        fact.Type == "HostRequestSent" && ++requests <= 2 ||
                        fact.Type == "FleetSegmentEntered" && ++movements == 1)
                        save = true;
                }
                if (!save) continue;
                var snapshot = fixture.At($"{record.CommitSequence}.snapshot");
                var journal = fixture.At($"{record.CommitSequence}.jsonl");
                run.Save(snapshot);
                File.Copy(path, journal);
                saved.Add((journal, snapshot, run.Position));
            }
            final = run.Resume();
            Assert.True(requests >= 2);
            Assert.True(movements >= 1);
        }
        Assert.Empty(boundaries);
        var reference = SHA256.HashData(File.ReadAllBytes(path));
        foreach (var item in saved)
        {
            using (var restored = ProductionSessions.Restore(scenario, item.Journal, item.Snapshot))
            {
                Assert.Equal(item.Position, restored.Position);
                var continued = restored.Resume();
                Assert.Equal(CanonicalJson.Hash(final), CanonicalJson.Hash(continued));
            }
            Assert.Equal(reference, SHA256.HashData(File.ReadAllBytes(item.Journal)));
        }
    }

    [Fact]
    public void InvalidSnapshotOrJournalIsRejectedBeforeAnyAppend()
    {
        using var fixture = new IntegrationFixture();
        var scenario = Load("gate3br_minimal");
        var path = fixture.At("paused.jsonl");
        var snapshot = fixture.At("checkpoint.json");
        using (var run = ProductionSessions.Create(scenario, path))
        {
            run.RunUntil(new SimTime(45));
            run.Save(snapshot);
        }
        var prefix = File.ReadAllBytes(path);
        var corrupt = fixture.Write("corrupt.json", "{}");
        var wrongVersion = fixture.Write("version.json", File.ReadAllText(snapshot).Replace("\"schemaVersion\":1", "\"schemaVersion\":2"));
        Assert.Throws<InvalidDataException>(() => ProductionSessions.Restore(scenario, path, corrupt));
        Assert.Throws<InvalidDataException>(() => ProductionSessions.Restore(scenario, path, wrongVersion));
        Assert.Throws<InvalidDataException>(() => ProductionSessions.Restore(Load("gate3b_single_lot"), path, snapshot));
        Assert.Equal(prefix, File.ReadAllBytes(path));
        var torn = fixture.At("torn.jsonl");
        File.Copy(path, torn);
        File.AppendAllText(torn, "{");
        Assert.Throws<InvalidDataException>(() => ProductionSessions.Restore(scenario, torn, snapshot));
        Assert.Equal(prefix.Length + 1, new FileInfo(torn).Length);
        using (var restored = ProductionSessions.Restore(scenario, path, snapshot))
            restored.Resume();
        var complete = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => ProductionSessions.Restore(scenario, path, snapshot));
        Assert.Equal(complete, File.ReadAllBytes(path));
    }
}
