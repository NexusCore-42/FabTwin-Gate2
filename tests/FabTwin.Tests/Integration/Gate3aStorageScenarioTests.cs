using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3aStorageScenarioTests
{
    [Theory]
    [InlineData("stocker", "StockerSlot")]
    [InlineData("buffer", "BufferSlot")]
    public async Task BackpressureKeepsVehicleUnassignedUntilAuthoritativePickupReleasesCapacity(string resource, string locationKind)
    {
        using var fixture = new IntegrationFixture();
        var path = Path.Combine(IntegrationFixture.RepositoryRoot, "configs", "scenarios", $"gate3a_{resource}_full.yaml");
        var journal = fixture.At("released.jsonl");
        var online = await IntegrationFixture.RunAsync("gate3a-run", path, journal);
        Assert.True(online.ExitCode == 0, online.StandardError + online.StandardOutput);
        Assert.Equal(online, await IntegrationFixture.RunAsync("gate3a-replay", journal));
        var facts = JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts).ToArray();
        var waitingProgress = facts.Where(fact => fact.Type == McsModule.ProgressedFact && fact.Subject == "incoming")
            .Select(fact => (Fact: fact, Order: CanonicalJson.Deserialize<TransportOrder>(fact.Payload)))
            .Where(item => item.Order.Status == TransportOrderStatus.WaitingForResources).ToArray();
        var initialWait = Assert.Single(waitingProgress, item => item.Order.LastProgress?.Reason == "destination-occupied").Fact;
        var clearedWait = Assert.Single(waitingProgress, item => item.Order.LastProgress?.Reason is null).Fact;
        var incumbentPickup = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("carrier").GetProperty("value").GetString() == "incumbent" &&
            fact.Payload.GetProperty("from").GetProperty("kind").GetString() == locationKind);
        var inboundAssignment = Assert.Single(facts, fact => fact.Type == FleetModule.AssignedFact &&
            fact.Payload.GetProperty("execution").GetProperty("demand").GetProperty("orderId").GetString() == "incoming");
        Assert.True(initialWait.Id.CommitSequence < incumbentPickup.Id.CommitSequence);
        Assert.True(incumbentPickup.Id.CommitSequence < clearedWait.Id.CommitSequence);
        Assert.True(clearedWait.Id.CommitSequence < inboundAssignment.Id.CommitSequence);
        Assert.Equal(incumbentPickup.OccurredAt, inboundAssignment.OccurredAt);
        var inboundDelivery = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("carrier").GetProperty("value").GetString() == "inbound" &&
            fact.Payload.GetProperty("to").GetProperty("kind").GetString() == locationKind);
        Assert.True(inboundAssignment.Id.CommitSequence < inboundDelivery.Id.CommitSequence);

        using var finished = JsonDocument.Parse(online.StandardOutput);
        Assert.Empty(finished.RootElement.GetProperty("storageWaits").EnumerateArray());
        Assert.All(finished.RootElement.GetProperty("orders").EnumerateArray(),
            order => Assert.Equal("Completed", order.GetProperty("status").GetString()));

        string yaml = File.ReadAllText(path);
        var reliefStart = yaml.IndexOf("  - id: relief-input", StringComparison.Ordinal);
        Assert.True(reliefStart > 0);
        var blockedPath = fixture.Write("without-relief.yaml", yaml[..reliefStart]);
        string blockedJournal = fixture.At("blocked.jsonl");
        var blocked = await IntegrationFixture.RunAsync("gate3a-run", blockedPath, blockedJournal);
        Assert.True(blocked.ExitCode == 4, blocked.StandardError + blocked.StandardOutput);
        using var waiting = JsonDocument.Parse(blocked.StandardOutput);
        var waitingState = waiting.RootElement;
        Assert.Equal("blocked", waitingState.GetProperty("status").GetString());
        Assert.Empty(waitingState.GetProperty("executions").EnumerateArray());
        Assert.All(waitingState.GetProperty("vehicles").EnumerateArray(), vehicle =>
            Assert.Equal(JsonValueKind.Null, vehicle.GetProperty("executionId").ValueKind));
        var wait = Assert.Single(waitingState.GetProperty("storageWaits").EnumerateArray());
        Assert.Equal("destination-occupied", wait.GetProperty("reason").GetString());
        Assert.Equal("incoming", wait.GetProperty("orderId").GetString());
        Assert.Equal(locationKind, wait.GetProperty("slot").GetProperty("kind").GetString());
        Assert.Equal("incumbent", Assert.Single(wait.GetProperty("occupants").EnumerateArray()).GetProperty("value").GetString());
        Assert.DoesNotContain(JsonlJournal.Read(blockedJournal).Entries.SelectMany(entry => entry.Record.Facts),
            fact => fact.Type == MaterialModule.CarrierMovedFact);
    }
}
