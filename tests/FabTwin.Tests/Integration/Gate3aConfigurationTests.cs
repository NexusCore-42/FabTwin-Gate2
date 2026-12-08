using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts.Gate2;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3aConfigurationTests
{
    [Fact]
    public async Task AddingAThirdVehicleInYamlPreservesAssignmentsAndSupportsFleetReplay()
    {
        const string third = """
              - id: oht-c
                initialNode: port-b-node
                health: Faulted

            """;
        string yaml = FixtureYaml().Replace("endpoints:", third + "endpoints:", StringComparison.Ordinal);
        var configuration = Gate3aScenarioConfiguration.Parse(yaml);
        Assert.Equal(3, configuration.Fleet.Vehicles.Length);
        Assert.Contains(new CarrierLocation(CarrierLocationKind.Oht, "oht-c", 1), configuration.Scenario.Material.CarrierPositions);

        using var fixture = new IntegrationFixture();
        string path = fixture.Write("third-vehicle.yaml", yaml);
        string journalPath = fixture.At("fleet.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, journalPath);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        var replay = await IntegrationFixture.RunAsync("gate3a-replay", journalPath);
        Assert.Equal(run, replay);

        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal(3, summary.RootElement.GetProperty("vehicleCount").GetInt32());
        Assert.Equal(2, summary.RootElement.GetProperty("carrierCount").GetInt32());
        Assert.Equal(2, summary.RootElement.GetProperty("orderCount").GetInt32());
        var assignedVehicles = summary.RootElement.GetProperty("executions").EnumerateArray()
            .ToDictionary(execution => execution.GetProperty("orderId").GetString()!,
                execution => execution.GetProperty("vehicleId").GetString(), StringComparer.Ordinal);
        Assert.Equal(2, assignedVehicles.Count);
        Assert.Equal("oht-a", assignedVehicles["order-a"]);
        Assert.Equal("oht-b", assignedVehicles["order-b"]);
        Assert.Equal(2, JsonlJournal.Read(journalPath).Entries.SelectMany(entry => entry.Record.Facts)
            .Count(fact => fact.Type == FleetModule.AssignedFact));
    }

    [Theory]
    [InlineData("  - id: oht-b", "  - id: oht-a", "unique")]
    [InlineData("    initialNode: buffer-node", "    initialNode: stock-node", "Initial vehicle positions")]
    [InlineData("    from: stock-node", "    from: missing-node", "invalid resources")]
    [InlineData("    zone: shared", "    zone: missing-zone", "invalid resources")]
    [InlineData("    travelMicroseconds: 10", "    travelMicroseconds: 0", "positive")]
    [InlineData("    to: stock-node", "    to: port-a-node", "unreachable")]
    [InlineData("    equipment: etch-a", "    equipment: missing-tool", "configured equipment port")]
    public void RejectsInvalidFleetConfiguration(string existing, string replacement, string problem)
    {
        string yaml = FixtureYaml().Replace(existing, replacement, StringComparison.Ordinal);
        var error = Assert.Throws<ScenarioConfigurationException>(() => Gate3aScenarioConfiguration.Parse(yaml));
        Assert.Contains(problem, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AWaitingNodeCanBelongToAControlZone()
    {
        string yaml = FixtureYaml().Replace("  - id: port-a-node\n    capacity: 1",
            "  - id: port-a-node\n    capacity: 1\n    zone: shared", StringComparison.Ordinal);
        var configuration = Gate3aScenarioConfiguration.Parse(yaml);
        Assert.Equal("shared", configuration.Fleet.Nodes.Single(node => node.Id == "port-a-node").Zone);
    }

    [Theory]
    [InlineData("fleet.request")]
    [InlineData("fleet.assign")]
    [InlineData("mcs.observe")]
    public async Task RejectsAnExternallyInjectedInternalTransportCommand(string command)
    {
        using var fixture = new IntegrationFixture();
        string yaml = FixtureYaml().Replace($"type: {McsCommands.Request}", $"type: {command}", StringComparison.Ordinal);
        string path = fixture.Write("forged-command.yaml", yaml);
        string journal = fixture.At("not-created.jsonl");
        var result = await IntegrationFixture.RunAsync("gate3a-run", path, journal);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("internal timer", result.StandardError, StringComparison.Ordinal);
        Assert.False(File.Exists(journal));
    }

    private static string FixtureYaml() => File.ReadAllText(Path.Combine(
        IntegrationFixture.RepositoryRoot, "tests", "FabTwin.Tests", "Fixtures", "gate3a_fleet.yaml")).ReplaceLineEndings("\n");
}
