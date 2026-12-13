using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class FaultSnapshotTests
{
    private static string Acceptance(string name) =>
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", name);

    private static readonly string Scenario = Acceptance("gate3br_minimal.yaml");
    private const string Loaded = "gate3br1_loaded_rules.json";

    [Theory]
    [InlineData(Loaded, FleetModule.SegmentEnteredFact)]
    [InlineData(Loaded, FleetModule.RecoveryRequiredFact)]
    [InlineData("gate3br1_robot_rules.json", EquipmentFacts.WaferTransferPaused)]
    [InlineData("gate3br_chamber_rules.json", EquipmentFacts.WorkPaused)]
    public async Task ResumePreservesFaultBoundaryAndProducesIdenticalJournal(string ruleFile, string boundary)
    {
        using var fixture = new IntegrationFixture();
        var rules = Acceptance(ruleFile);
        var continuous = fixture.At("continuous.jsonl");
        var interrupted = fixture.At("interrupted.jsonl");
        var path = fixture.At("checkpoint.json");
        var run = await IntegrationFixture.RunAsync("gate3b-inject", Scenario, continuous, rules);
        run.AssertSuccess();
        using var result = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("completed", result.RootElement.GetProperty("status").GetString());
        Assert.True(result.RootElement.GetProperty("invariantsPassed").GetBoolean());
        var rows = JsonlJournal.Read(continuous).Entries.Select(e => e.Record).ToArray();
        var time = rows.First(r => r.Facts.Any(f => f.Type == boundary)).Now;
        var pause = await IntegrationFixture.RunAsync("gate3b-inject", Scenario, interrupted, rules,
            "--until", time.Microseconds.ToString(CultureInfo.InvariantCulture), path);
        pause.AssertSuccess();
        var snapshot = new JsonSnapshotStore(path).Load();
        Assert.Equal(time, snapshot.Checkpoint.Now);
        var progress = snapshot.ExperimentState!.Value.GetProperty("progress");
        var state = snapshot.Checkpoint.State;
        var material = CanonicalJson.Deserialize<MaterialState>(state.Get(MaterialModule.StateKey)!.Value);
        var equipment = CanonicalJson.Deserialize<EquipmentState>(state.Get(EquipmentState.Key(new("etch-a")))!.Value);
        switch (boundary)
        {
            case FleetModule.SegmentEnteredFact:
                Assert.Equal(2, progress[0].GetProperty("occurrence").GetInt32());
                Assert.Equal(1, progress[0].GetProperty("matches").GetInt32());
                Assert.False(progress[0].GetProperty("triggered").GetBoolean());
                break;
            case FleetModule.RecoveryRequiredFact:
                var fleet = CanonicalJson.Deserialize<FleetState>(state.Get(FleetModule.StateKey)!.Value);
                var oht = Assert.Single(fleet.Vehicles);
                Assert.Equal(FleetHealth.Faulted, oht.Health);
                Assert.Equal("stock-to-a", oht.Segment);
                Assert.True(oht.Permit!.Loaded);
                Assert.Contains("shared", oht.Permit.Zones);
                var execution = Assert.Single(fleet.Executions);
                Assert.Equal(9, execution.RemainingTravel.Microseconds);
                Assert.Equal(execution.ReservationId, Assert.Single(material.CarrierReservations).ReservationId);
                Assert.Equal(new CarrierLocation(CarrierLocationKind.Oht, oht.Id, 1), Assert.Single(material.Carriers).Location);
                Assert.Equal(WaferLocationKind.CarrierSlot, Assert.Single(material.Wafers).Location.Kind);
                break;
            case EquipmentFacts.WaferTransferPaused:
                var transfer = Assert.Single(equipment.Robots).Transfer!;
                Assert.True(transfer.IsPaused);
                Assert.Equal(1, transfer.Remaining.Microseconds);
                Assert.Equal(WaferLocationKind.RobotEndEffector, transfer.Effector.Kind);
                Assert.Equal(transfer.Effector, Assert.Single(material.Wafers).Location);
                Assert.Equal(new WaferReservation(transfer.ReservationId, transfer.Wafer, transfer.Destination),
                    Assert.Single(material.WaferReservations));
                break;
            case EquipmentFacts.WorkPaused:
                var work = Assert.Single(equipment.Chambers).Work!;
                Assert.True(work.IsPaused);
                Assert.Equal(9, work.Remaining.Microseconds);
                Assert.True(progress[0].GetProperty("applied").GetBoolean());
                Assert.Equal("experiment/recover-first-etch", progress[1].GetProperty("scheduledCommandId").GetString());
                Assert.Equal(13, progress[1].GetProperty("remainingMicroseconds").GetInt64());
                break;
        }
        var resume = await IntegrationFixture.RunAsync("gate3b-inject", Scenario, interrupted, rules, "--resume", path);
        resume.AssertSuccess();
        Assert.Equal(run, resume);
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3b-replay", interrupted));
        Assert.Equal(File.ReadAllBytes(continuous), File.ReadAllBytes(interrupted));
        foreach (var rule in progress.EnumerateArray())
            Assert.Single(rows, r => r.Input?.CommandId == "experiment/" + rule.GetProperty("id").GetString());
        Assert.Single(rows.SelectMany(r => r.Facts), f => f.Type == EquipmentFacts.ProcessingCompleted);
    }

    [Fact]
    public async Task ChangedRulesOrRehashedCounterMismatchCannotAppendToPrefix()
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.At("checkpoint.json");
        var journal = fixture.At("partial.jsonl");
        var rules = Acceptance(Loaded);
        (await IntegrationFixture.RunAsync("gate3b-inject", Scenario, journal, rules, "--until", "5", path)).AssertSuccess();
        var original = File.ReadAllBytes(journal);
        var saved = new JsonSnapshotStore(path).Load();
        var progress = JsonNode.Parse(saved.ExperimentState!.Value.GetRawText())!;
        progress["progress"]![0]!["matches"] = 0;
        var wrong = fixture.At("wrong.json");
        new JsonSnapshotStore(wrong).SaveNew(saved.Checkpoint, saved.Position, JsonSerializer.SerializeToElement(progress));
        var changed = Acceptance("gate3br1_robot_rules.json");
        Assert.Equal(1, (await IntegrationFixture.RunAsync("gate3b-inject", Scenario, journal, changed, "--resume", path)).ExitCode);
        Assert.Equal(1, (await IntegrationFixture.RunAsync("gate3b-inject", Scenario, journal, rules, "--resume", wrong)).ExitCode);
        Assert.Equal(1, (await IntegrationFixture.RunAsync("gate3b-resume", Scenario, journal, path)).ExitCode);
        Assert.Equal(original, File.ReadAllBytes(journal));
    }
}
