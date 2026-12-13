using FabTwin.Amhs;
using FabTwin.Cli.Configuration;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class WeightedRoutingTests
{
    [Fact]
    public void TravelTimeImprovesAnAlreadyDiscoveredDirectRoute()
    {
        FleetDefinition fleet = new([], [], [
            new("direct", "a", "c", new(10), 1),
            new("left", "a", "b", new(1), 1),
            new("right", "b", "c", new(1), 1),
            new("other", "a", "d", new(1), 1),
            new("exit", "d", "c", new(1), 1)], [], []);
        Assert.Equal("direct", Assert.Single(FleetTopology.Route(fleet, "a", "c")).Id);
        var weighted = fleet with { Routing = RoutingPolicy.TravelDurationV1 };
        foreach (var graph in new[] { weighted, weighted with { Segments = [.. weighted.Segments.Reverse()] } })
        {
            var route = FleetTopology.Route(graph, "a", "c");
            Assert.Equal(new[] { "left", "right" }, route.Select(edge => edge.Id));
            Assert.Equal(2, route.Sum(edge => edge.Duration.Microseconds));
        }
    }

    [Fact]
    public async Task WeightedRoutingRunsThroughProductionCustodyAndReplay()
    {
        using var fixture = new IntegrationFixture();
        var yaml = File.ReadAllText(Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3b_single_lot.yaml"));
        var scenario = fixture.Write("weighted.yaml", yaml + "\nrouting:\n  - policy: TravelDurationV1\n");
        Assert.Equal(RoutingPolicy.TravelDurationV1, Gate3bScenarioConfiguration.Load(scenario).Logistics.Fleet.Routing);
        var journal = fixture.At("weighted.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", scenario, journal);
        run.AssertSuccess();
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3b-replay", journal));
    }
}
