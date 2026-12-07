using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class ConfigurationTests
{
    [Fact]
    public void Parse_PreservesQuotedValuesAndAllowsCommandsAfterTheHorizon()
    {
        var scenario = ScenarioConfiguration.Parse(IntegrationFixture.Scenario);

        Assert.Equal(1, scenario.SchemaVersion);
        Assert.Equal(73UL, scenario.Seed);
        Assert.Equal(12L, scenario.UntilMicroseconds);
        Assert.Equal(20, scenario.MaxEventsPerTime);
        Assert.Equal(8, scenario.MaxDelta);
        Assert.Equal(5, scenario.Commands.Length);

        var first = scenario.Commands[0];
        Assert.Equal("domain-first", first.Id);
        Assert.Equal(4L, first.AtMicroseconds);
        Assert.Equal(EventPhase.Domain, first.Phase);
        Assert.Equal("first: 物料 # preserved", first.Message);
        Assert.Equal("zero-delay child", first.Then);
        Assert.Equal("shared", first.RandomStream);
        Assert.Equal(EventPhase.Completion, scenario.Commands[1].Phase);
        Assert.Equal(EventPhase.Availability, scenario.Commands[2].Phase);
        Assert.Equal(20L, scenario.Commands[^1].AtMicroseconds);
    }

    [Fact]
    public void Parse_AcceptsAnExplicitlyEmptyCommandList()
    {
        var scenario = ScenarioConfiguration.Parse("""
            # An empty Gate 1 scenario still has a deterministic horizon.
            schemaVersion: 1
            seed: 0
            untilMicroseconds: 0
            commands: []
            """);

        Assert.Empty(scenario.Commands);
        Assert.Equal(0L, scenario.UntilMicroseconds);
    }

    [Theory]
    [InlineData("schemaVersion: 1", "schemaVersion: 2")]
    [InlineData("schemaVersion: 1", "schemaVersion: 1\nschemaVersion: 1")]
    [InlineData("seed: 73", "seed: -1")]
    [InlineData("seed: 73", "seed: 18446744073709551616")]
    [InlineData("seed: 73", "seed: &shared 73")]
    [InlineData("untilMicroseconds: 12", "untilMicroseconds: invalid")]
    [InlineData("maxEventsPerTime: 20", "maxEventsPerTime: 0")]
    [InlineData("maxDelta: 8", "maxDelta: -1")]
    [InlineData("commands:", "commands:\nunknownKey: true")]
    [InlineData("atMicroseconds: 4", "atMicroseconds: -1")]
    [InlineData("phase: domain", "phase: dispatch")]
    [InlineData("id: later", "id: domain-first")]
    [InlineData("message: \"earlier phase\"", "unknownCommandKey: \"earlier phase\"")]
    [InlineData("message: \"earlier phase\"", "message: \"earlier phase\"\n    message: second")]
    [InlineData("message: \"earlier phase\"", "message: \"unterminated")]
    public void Parse_RejectsInvalidOrAmbiguousConfiguration(string original, string replacement)
    {
        var invalid = IntegrationFixture.Scenario.Replace(original, replacement, StringComparison.Ordinal);

        Assert.Throws<ScenarioConfigurationException>(() => ScenarioConfiguration.Parse(invalid));
    }
}
