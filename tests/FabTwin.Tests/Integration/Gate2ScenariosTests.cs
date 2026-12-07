using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using FabTwin.Simulation;
using Xunit;
using Fact = FabTwin.Contracts.Fact;

namespace FabTwin.Tests.Integration;

public sealed class Gate2ScenariosTests
{
    [Theory]
    [InlineData("cleaning", "CLEAN-R1")]
    [InlineData("consumables", "CON-R1")]
    public async Task ServiceReservesTheChamberAndRestoresProcessingCapacity(string tool, string recipe)
    {
        using var fixture = new IntegrationFixture();
        var equipment = new EquipmentId(tool);
        var chamber = new ChamberId("ch");
        var wafer = new WaferId("w");
        var inside = new WaferLocation(WaferLocationKind.ChamberSlot, tool, chamber.Value, 1);
        var buffer = new WaferLocation(WaferLocationKind.BufferSlot, tool, "service-buffer", 1);
        var takeOut = new TransferWafer(equipment, new("arm"), 1, wafer, inside, buffer);
        var bringBack = takeOut with { From = buffer, To = inside };
        var setup = new SetupChamber(equipment, chamber, recipe);
        var process = new StartProcessing(equipment, chamber, recipe, [wafer]);
        var path = WriteScenario(fixture, [
            new WaferRecord(wafer, inside)], [
            Cmd("setup", 1, EquipmentCommands.Setup, setup),
            Cmd("first", 4, EquipmentCommands.Start, process), Cmd("second", 10, EquipmentCommands.Start, process),
            Cmd("exhausted", 15, EquipmentCommands.Start, process),
            Cmd("out", 16, EquipmentCommands.BeginTransfer, takeOut),
            Cmd("service", 19, BehaviorCommands.Service, new ServiceChamber(equipment, chamber)),
            Cmd("blocked", 20, EquipmentCommands.BeginTransfer, bringBack),
            Cmd("return", 26, EquipmentCommands.BeginTransfer, bringBack),
            Cmd("restored", 30, EquipmentCommands.Start, process)]);
        var run = await IntegrationFixture.RunAsync("gate2-run", path, fixture.At("behavior.jsonl"));
        Assert.Contains("\"processedWafers\":3", run.StandardOutput, StringComparison.Ordinal);
        var records = JsonlJournal.Read(fixture.At("behavior.jsonl")).Entries.Select(entry => entry.Record).ToArray();
        Assert.Equal(CommitOutcome.Rejected, records.Single(item => item.Trigger?.Command.CommandId == "exhausted").Outcome);
        Assert.Equal(CommitOutcome.Rejected, records.Single(item => item.Trigger?.Command.CommandId == "blocked").Outcome);
        Assert.Single(records.SelectMany(item => item.Facts), fact => fact.Type == "ChamberServiceCompleted");
    }

    [Theory]
    [InlineData("inline", "INLINE-R1", false, 0)]
    [InlineData("wet", "WET-R1", true, 4)]
    public async Task InlineStationsOverlapWhileWetPhasesRetainTheSharedResource(string tool, string recipe, bool shared, int phaseFacts)
    {
        using var fixture = new IntegrationFixture();
        var equipment = new EquipmentId(tool);
        var first = new ChamberId("station-one");
        var second = new ChamberId("station-two");
        var a = new WaferId("first-wafer");
        var b = new WaferId("second-wafer");
        var secondProcess = new StartProcessing(equipment, second, recipe, [b]);
        var commands = new List<string>
        {
            Cmd("setup-first", 1, EquipmentCommands.Setup, new SetupChamber(equipment, first, recipe)),
            Cmd("setup-second", 1, EquipmentCommands.Setup, new SetupChamber(equipment, second, recipe)),
            Cmd("first", 4, EquipmentCommands.Start, new StartProcessing(equipment, first, recipe, [a])),
            Cmd("second", 5, EquipmentCommands.Start, secondProcess)
        };
        if (shared)
            commands.Add(Cmd("second-retry", 9, EquipmentCommands.Start, secondProcess));
        var path = WriteScenario(fixture, [
            new WaferRecord(a, new(WaferLocationKind.ChamberSlot, tool, first.Value, 1)),
            new WaferRecord(b, new(WaferLocationKind.ChamberSlot, tool, second.Value, 1))], commands);
        var run = await IntegrationFixture.RunAsync("gate2-run", path, fixture.At("behavior.jsonl"));
        Assert.Contains("\"processedWafers\":2", run.StandardOutput, StringComparison.Ordinal);
        var records = JsonlJournal.Read(fixture.At("behavior.jsonl")).Entries.Select(entry => entry.Record).ToArray();
        var secondStart = records.Single(item => item.Trigger?.Command.CommandId == "second");
        Assert.Equal(shared ? CommitOutcome.Rejected : CommitOutcome.Applied, secondStart.Outcome);
        Assert.Equal(phaseFacts, records.SelectMany(item => item.Facts).Count(fact => fact.Type == EquipmentFacts.ProcessingPhaseCompleted));
    }

    [Theory]
    [InlineData("gate2_happy_path.yaml", "completed", 0)]
    [InlineData("gate2_e84_timeout.yaml", "completed", 0)]
    [InlineData("gate2_chamber_fault.yaml", "recoverable", 4)]
    [InlineData("gate2_batch_furnace.yaml", "completed", 0)]
    [InlineData("gate2_metrology.yaml", "completed", 0)]
    public async Task ScenariosAreDeterministicReplayableAndConserveMaterial(string name, string status, int exitCode)
    {
        using var fixture = new IntegrationFixture();
        var scenario = Scenario(name);
        string firstPath = fixture.At("first.jsonl");
        string secondPath = fixture.At("second.jsonl");
        var first = await IntegrationFixture.RunAsync("gate2-run", scenario, firstPath);
        Assert.Equal(exitCode, first.ExitCode);
        var second = await IntegrationFixture.RunAsync("gate2-run", scenario, secondPath);
        var replay = await IntegrationFixture.RunAsync("gate2-replay", firstPath);
        Assert.Equal(first, second);
        Assert.Equal(first, replay);
        Assert.Equal(File.ReadAllBytes(firstPath), File.ReadAllBytes(secondPath));
        using var result = JsonDocument.Parse(first.StandardOutput);
        Assert.Equal(status, result.RootElement.GetProperty("status").GetString());

        var journal = JsonlJournal.Read(firstPath);
        var records = journal.Entries.Select(entry => entry.Record).ToArray();
        var final = SimulationReplay.Restore(null, records, new Reducer());
        var ledger = Read<MaterialState>(final, MaterialModule.StateKey);
        var seed = Gate2ScenarioConfiguration.Load(scenario).Material;
        Assert.Equal(seed.Carriers.Select(item => item.Id), ledger.Carriers.Select(item => item.Id));
        Assert.Equal(seed.Wafers.Select(item => item.Id), ledger.Wafers.Select(item => item.Id));
        Assert.Equal(ledger.Carriers.Length, ledger.Carriers.Select(item => item.Location).Distinct().Count());
        Assert.Equal(ledger.Wafers.Length, ledger.Wafers.Select(item => item.Location).Distinct().Count());
        Assert.Empty(ledger.CarrierReservations);
        Assert.Empty(ledger.WaferReservations);
        Assert.Equal(result.RootElement.GetProperty("stateHash").GetString(), CanonicalJson.Hash(final.State));
        switch (name)
        {
            case "gate2_happy_path.yaml":
                AssertHappyPath(final, ledger);
                break;
            case "gate2_e84_timeout.yaml":
                Assert.Contains(records.SelectMany(item => item.Facts), fact => fact.Type.Contains("RecoveryRequired", StringComparison.Ordinal));
                Assert.Equal(CarrierLocationKind.LoadPort, Assert.Single(ledger.Carriers).Location.Kind);
                break;
            case "gate2_chamber_fault.yaml":
                AssertDegradedTool(final, ledger, records);
                break;
            case "gate2_batch_furnace.yaml":
                var batches = Read<BehaviorState>(final, BehaviorState.Key(new("furnace"))).Batches;
                Assert.Equal([2, 1], batches.Select(batch => batch.Carriers.Length).ToArray());
                Assert.All(batches, batch => Assert.Equal(SpecialRunStatus.Completed, batch.Status));
                Assert.Equal(seed.Wafers.Select(item => item.Location), ledger.Wafers.Select(item => item.Location));
                break;
            case "gate2_metrology.yaml":
                var measurements = Read<BehaviorState>(final, BehaviorState.Key(new("metro"))).Measurements;
                Assert.Equal(["slot-2", "slot-12"], measurements.Select(item => item.WaferId.Value).ToArray());
                Assert.All(measurements, result =>
                {
                    Assert.True(result.Validity);
                    Assert.Equal(new SimTime(9), result.SimulationTime);
                    Assert.Equal("nm", result.Unit);
                });
                Assert.Equal(seed.Wafers.Select(item => item.Location), ledger.Wafers.Select(item => item.Location));
                Assert.Equal(0, ledger.FindWafer(new("slot-5"))!.Version);
                break;
        }
    }

    [FactAttribute]
    public async Task QueuedButUnstartedControlJobIsReportedAsDeadlocked()
    {
        using var fixture = new IntegrationFixture();
        var source = File.ReadAllText(Scenario("gate2_happy_path.yaml"));
        var path = fixture.Write("queued.yaml", source[..source.IndexOf("  - id: start-cj", StringComparison.Ordinal)]);
        var run = await IntegrationFixture.RunAsync("gate2-run", path, fixture.At("queued.jsonl"));
        Assert.Equal(4, run.ExitCode);
        Assert.Contains("\"status\":\"deadlocked\"", run.StandardOutput, StringComparison.Ordinal);
    }

    [FactAttribute]
    public async Task AStrictBatchExpiresAndLeavesWafersInTheirOriginalCarriers()
    {
        using var fixture = new IntegrationFixture();
        string configs = Path.Combine(IntegrationFixture.RepositoryRoot, "configs");
        fixture.Write("strict-archetypes.yaml", File.ReadAllText(Path.Combine(configs, "archetypes.yaml"))
            .Replace("\"allowPartial\":true", "\"allowPartial\":false", StringComparison.Ordinal));
        var source = File.ReadAllText(Scenario("gate2_batch_furnace.yaml"))
            .Replace("../archetypes.yaml", "strict-archetypes.yaml", StringComparison.Ordinal)
            .Replace("../tools_seed.yaml", Path.Combine(configs, "tools_seed.yaml").Replace('\\', '/'), StringComparison.Ordinal);
        var scenario = fixture.Write("strict.yaml", source[..source.IndexOf("  - id: join-7", StringComparison.Ordinal)]);
        var log = fixture.At("strict.jsonl");
        var run = await IntegrationFixture.RunAsync("gate2-run", scenario, log);
        Assert.Equal(4, run.ExitCode);
        Assert.Contains("\"status\":\"failed\"", run.StandardOutput, StringComparison.Ordinal);
        var records = JsonlJournal.Read(log).Entries.Select(entry => entry.Record);
        var state = SimulationReplay.Restore(null, records, new Reducer());
        Assert.Equal(SpecialRunStatus.Expired, Assert.Single(Read<BehaviorState>(state, BehaviorState.Key(new("furnace"))).Batches).Status);
        Assert.All(Read<MaterialState>(state, MaterialModule.StateKey).Wafers, item => Assert.Equal(0, item.Version));
    }

    private static void AssertHappyPath(SimulationCheckpoint final, MaterialState ledger)
    {
        Assert.Equal(CarrierLocationKind.StockerSlot, Assert.Single(ledger.Carriers).Location.Kind);
        Assert.Equal(WaferLocationKind.CarrierSlot, Assert.Single(ledger.Wafers).Location.Kind);
        var jobs = Read<EquipmentJobs>(final, EquipmentJobs.Key(new("etch-a")));
        Assert.Equal(ControlJobStatus.Completed, Assert.Single(jobs.ControlJobs).Status);
        Assert.Single(Assert.Single(jobs.ProcessJobs).Processed);
        var host = Read<EapState>(final, EapModule.StateKey);
        Assert.Equal(4, host.SubstrateHistory.Length);
        Assert.Null(Assert.Single(host.Carriers).Carrier);
    }

    private static void AssertDegradedTool(SimulationCheckpoint final, MaterialState material, CommitRecord[] records)
    {
        var tool = Read<EquipmentState>(final, EquipmentState.Key(new("etch-four")));
        var clone = Read<EquipmentState>(final, EquipmentState.Key(new("etch-clone")));
        Assert.Equal(EquipmentHealth.Degraded, tool.Health);
        Assert.Equal(EquipmentHealth.Up, clone.Health);
        Assert.Equal(3, tool.Chambers.Count(chamber => chamber.IsUsable));
        Assert.True(tool.Chambers.Single(chamber => chamber.Definition.Id.Value == "c1").Work?.IsPaused);
        Assert.Equal("c1", material.FindWafer(new("interrupted"))!.Location.Position);
        Assert.Equal("ETCH-R2", Assert.Single(clone.Definition.RecipeIds));
        Assert.Equal(13, clone.Chambers[0].Definition.Recipes[0].ProcessingDuration.Microseconds);
        var completions = records.SelectMany(record => record.Facts)
            .Where(fact => fact.Type == EquipmentFacts.ProcessingCompleted && fact.Subject == "etch-four")
            .Select(fact => CanonicalJson.Deserialize<ChamberChanged>(fact.Payload).Chamber.Definition.Id.Value);
        Assert.Equal(["c2", "c3"], completions.ToArray());
    }

    private static T Read<T>(SimulationCheckpoint checkpoint, string key) =>
        CanonicalJson.Deserialize<T>(checkpoint.State.Get(key)!.Value);

    private static string Scenario(string name) => Path.Combine(IntegrationFixture.RepositoryRoot, "configs", "scenarios", name);

    private static string WriteScenario(IntegrationFixture fixture, IReadOnlyList<WaferRecord> wafers, IReadOnlyList<string> commands)
    {
        static string Config(string file) => Path.Combine(IntegrationFixture.RepositoryRoot, "configs", file).Replace('\\', '/');
        var header = $"""
            schemaVersion: 2
            seed: 928
            untilMicroseconds: 45
            archetypesFile: {Config("archetypes.yaml")}
            toolsFile: {Config("tools_seed.yaml")}
            wafers:
            """;
        var material = wafers.Select(item => $"""
              - id: {item.Id.Value}
                kind: {item.Location.Kind}
                owner: {item.Location.Owner}
                position: {item.Location.Position}
                slot: {item.Location.Slot}
            """);
        return fixture.Write("behavior.yaml", string.Join('\n', [header, .. material, "commands:", .. commands]));
    }

    private static string Cmd<T>(string id, long time, string type, T payload) => $"""
          - id: {id}
            atMicroseconds: {time}
            phase: domain
            type: {type}
            target: test
            payload: {System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(payload))}
        """;

    private sealed class Reducer : IStateReducer
    {
        private readonly MaterialModule _material = new();
        private readonly EquipmentReducer _equipment = new();

        public SimulationState Apply(Fact fact, SimulationState state) => fact.Module switch
        {
            "material" => _material.Apply(fact, state),
            "equipment" => _equipment.Apply(fact, state),
            "amhs" => new AmhsModule(_material, new EquipmentModule(_material)).Apply(fact, state),
            "eap" => new EapModule(new EquipmentModule(_material)).Apply(fact, state),
            _ => throw new InvalidDataException($"Unknown module {fact.Module}.")
        };
    }
}
