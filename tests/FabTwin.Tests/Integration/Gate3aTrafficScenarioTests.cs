using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3aTrafficScenarioTests
{
    [Theory]
    [InlineData("normal_transport", false, false)]
    [InlineData("zone_contention", false, true)]
    [InlineData("segment_contention", true, true)]
    public async Task E84TransportCompletesWithDeterministicTrafficContention(string scenario, bool sameSegment, bool serialized)
    {
        using var fixture = new IntegrationFixture();
        var path = Path.Combine(IntegrationFixture.RepositoryRoot, "configs", "scenarios", $"gate3a_{scenario}.yaml");
        var firstJournal = fixture.At("first.jsonl");
        var secondJournal = fixture.At("second.jsonl");
        var first = await IntegrationFixture.RunAsync("gate3a-run", path, firstJournal);
        Assert.True(first.ExitCode == 0, first.StandardError + first.StandardOutput);
        var replay = await IntegrationFixture.RunAsync("gate3a-replay", firstJournal);
        var second = await IntegrationFixture.RunAsync("gate3a-run", path, secondJournal);
        Assert.Equal(first, replay);
        Assert.Equal(first, second);
        Assert.Equal(File.ReadAllBytes(firstJournal), File.ReadAllBytes(secondJournal));

        var facts = JsonlJournal.Read(firstJournal).Entries.SelectMany(entry => entry.Record.Facts).ToArray();
        var entries = facts.Where(fact => fact.Type == FleetModule.SegmentEnteredFact)
            .Select(fact => (fact.OccurredAt, Vehicle: ReadVehicle(fact))).ToArray();
        Assert.Equal(2, entries.Length);
        Assert.Equal("oht-a", entries[0].Vehicle.Id);
        Assert.Equal("oht-b", entries[1].Vehicle.Id);
        Assert.Equal(sameSegment, entries[0].Vehicle.Segment == entries[1].Vehicle.Segment);
        Assert.All(entries, entry =>
        {
            Assert.Null(entry.Vehicle.Node);
            var permit = Assert.IsType<TrafficPermit>(entry.Vehicle.Permit);
            Assert.True(permit.Loaded);
            Assert.Equal(entry.OccurredAt, permit.EnteredAt);
            Assert.Equal("shared", Assert.Single(permit.Zones));
        });

        var exits = facts.Where(fact => fact.Type == FleetModule.SegmentExitedFact)
            .Select(fact => (fact.OccurredAt, Vehicle: ReadVehicle(fact))).ToArray();
        Assert.Equal(2, exits.Length);
        foreach (var entry in entries)
        {
            var exit = Assert.Single(exits, item => item.Vehicle.Id == entry.Vehicle.Id);
            Assert.Null(exit.Vehicle.Segment);
            Assert.Null(exit.Vehicle.Permit);
            Assert.Equal(entry.Vehicle.Permit!.To, exit.Vehicle.Node);
            Assert.Equal(entry.Vehicle.Permit.Due, exit.OccurredAt);
        }
        Assert.Equal(serialized ? exits[0].OccurredAt : entries[0].OccurredAt, entries[1].OccurredAt);

        var transfers = facts.Where(fact => fact.Type == MaterialModule.CarrierMovedFact).ToArray();
        Assert.Equal(4, transfers.Length);
        Assert.Equal(new[] { "lp-a", "lp-b" }, transfers.Select(fact => fact.Payload.GetProperty("to"))
            .Where(location => location.GetProperty("kind").GetString() == "LoadPort")
            .Select(location => location.GetProperty("owner").GetString()).Order(StringComparer.Ordinal).ToArray());

        var completions = facts.Where(fact => fact.Type == McsModule.ProgressedFact)
            .Select(fact => (Fact: fact, Order: CanonicalJson.Deserialize<TransportOrder>(fact.Payload)))
            .Where(item => item.Order.Status == TransportOrderStatus.Completed).ToArray();
        Assert.Equal(2, completions.Length);
        foreach (var completion in completions)
        {
            var order = completion.Order;
            var actualDelivery = Assert.Single(transfers, fact =>
                fact.Payload.GetProperty("carrier").GetProperty("value").GetString() == order.Demand.Carrier.Value &&
                fact.Payload.GetProperty("to").GetProperty("owner").GetString() == order.Destination.Owner);
            var release = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierReleasedFact &&
                fact.Payload.GetProperty("reservationId").GetString() == order.LastProgress?.ReservationId);
            Assert.True(actualDelivery.Id.CommitSequence < release.Id.CommitSequence &&
                release.Id.CommitSequence < completion.Fact.Id.CommitSequence);
            Assert.True(order.LastProgress is { CustodyConfirmed: true });
        }

        using var summary = JsonDocument.Parse(first.StandardOutput);
        Assert.Equal("completed", summary.RootElement.GetProperty("status").GetString());
        Assert.All(summary.RootElement.GetProperty("orders").EnumerateArray(),
            order => Assert.Equal("Completed", order.GetProperty("status").GetString()));
        Assert.All(summary.RootElement.GetProperty("executions").EnumerateArray(),
            execution => Assert.Equal("Completed", execution.GetProperty("phase").GetString()));
    }

    private static FleetVehicle ReadVehicle(FabTwin.Contracts.Fact fact) =>
        CanonicalJson.Deserialize<FleetVehicle>(fact.Payload.GetProperty("vehicle"));
}
