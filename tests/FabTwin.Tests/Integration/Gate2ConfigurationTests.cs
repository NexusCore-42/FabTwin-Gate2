using FabTwin.Cli.Configuration;
using FabTwin.Contracts.Gate2;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate2ConfigurationTests
{
    [Fact]
    public async Task ConfiguredChamberFaultScenarioRunsAndReplays()
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.At("gate2.jsonl");
        var run = await IntegrationFixture.RunAsync("gate2-run", FixturePath, path);
        run.AssertSuccess();
        var replay = await IntegrationFixture.RunAsync("gate2-replay", path);
        replay.AssertSuccess();

        Assert.Equal(run.StandardOutput, replay.StandardOutput);
        Assert.Contains("\"status\":\"completed\"", run.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("\"waferCount\":5", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void ChamberAndRobotSlotsDeriveFromToolConfiguration()
    {
        var scenario = Gate2ScenarioConfiguration.Load(FixturePath);
        Assert.Equal("etch-a", Assert.Single(scenario.Equipment).Id.Value);
        Assert.Equal(2, scenario.Material.EquipmentPositions.Count(position => position.Kind == WaferLocationKind.ChamberSlot));
        Assert.Single(scenario.Material.EquipmentPositions.Where(position => position.Kind == WaferLocationKind.RobotEndEffector));
        Assert.Equal(4, scenario.Commands.Length);
        Assert.Equal(new[] { 2, 5, 21, 25 }, scenario.Material.Wafers
            .Where(wafer => wafer.Location.Kind == WaferLocationKind.CarrierSlot).Select(wafer => wafer.Location.Slot));
    }

    [Theory]
    [InlineData("slot: 25", "slot: 21", "unique valid slot")]
    [InlineData("slot: 25", "slot: 26", "unique valid slot")]
    [InlineData("owner: foup-a", "owner: unknown", "unique valid slot")]
    public void InvalidConfiguredWaferLocationsAreRejected(string source, string replacement, string reason)
    {
        string text = File.ReadAllText(FixturePath).Replace(source, replacement, StringComparison.Ordinal);
        var failure = Assert.Throws<ScenarioConfigurationException>(() => Gate2ScenarioConfiguration.Parse(text));
        Assert.Contains(reason, failure.Message, StringComparison.Ordinal);
    }

    private static string FixturePath => Path.Combine(
        IntegrationFixture.RepositoryRoot, "tests", "FabTwin.Tests", "Fixtures", "gate2_equipment.yaml");
}
