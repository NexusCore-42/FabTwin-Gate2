using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;
using JournalFact = FabTwin.Contracts.Fact;

namespace FabTwin.Tests.Integration;

public sealed class Gate3aRecoveryScenarioTests
{
    [Theory]
    [InlineData("loaded_oht_fault", "order-a", "foup-a")]
    [InlineData("destination_invalid", "order-a", "foup-a")]
    [InlineData("cancel_timeout", "order-b", "foup-b")]
    [InlineData("e84_recovery", "order-a", "foup-a")]
    public async Task FleetRecoveryPreservesCustodyUntilConfirmedAndReplays(
        string scenario, string recoveredOrder, string recoveredCarrier)
    {
        using var fixture = new IntegrationFixture();
        var path = ScenarioPath(scenario);
        var journal = fixture.At("recovered.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, journal);
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3a-replay", journal));

        var facts = ReadFacts(journal);
        var recovery = Assert.Single(facts, fact =>
            fact.Type == FleetModule.RecoveryRequiredFact && IsExecutionOrder(fact, recoveredOrder));
        var completion = Assert.Single(facts, fact => fact.Type == FleetModule.CompletedFact && IsExecutionOrder(fact, recoveredOrder));
        Assert.True(recovery.Id.CommitSequence < completion.Id.CommitSequence);
        var moves = facts.Where(fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("carrier").GetProperty("value").GetString() == recoveredCarrier).ToArray();
        Assert.Equal(2, moves.Length);
        Assert.Equal("Oht", moves[0].Payload.GetProperty("to").GetProperty("kind").GetString());
        Assert.True(moves[0].Id.CommitSequence < recovery.Id.CommitSequence);

        var terminal = Assert.Single(facts.Where(fact => fact.Type == McsModule.ProgressedFact && fact.Subject == recoveredOrder)
            .Select(fact => CanonicalJson.Deserialize<TransportOrder>(fact.Payload)),
            order => order.Status == TransportOrderStatus.Completed);
        Assert.True(terminal.LastProgress is { CustodyConfirmed: true });

        if (scenario == "e84_recovery")
        {
            Assert.True(moves[1].Id.CommitSequence < recovery.Id.CommitSequence);
            Assert.Contains(facts, fact => fact.Module == "equipment" && fact.Type == "E84PortChanged" &&
                fact.Id.CommitSequence == recovery.Id.CommitSequence);
            Assert.DoesNotContain(facts, fact => fact.Type == FleetModule.ResumedFact && IsExecutionOrder(fact, recoveredOrder));
        }
        else
        {
            Assert.True(recovery.Id.CommitSequence < moves[1].Id.CommitSequence);
            var resumption = Assert.Single(facts, fact =>
                fact.Type == FleetModule.ResumedFact && IsExecutionOrder(fact, recoveredOrder));
            var stopped = ReadVehicle(recovery);
            var resumed = ReadVehicle(resumption);
            Assert.NotNull(stopped.Permit);
            Assert.Equal(stopped.Segment, resumed.Segment);
            Assert.Equal(stopped.Permit!.Id, resumed.Permit!.Id);
            Assert.DoesNotContain(facts, fact => fact.Type == FleetModule.SegmentExitedFact &&
                recovery.Id.CommitSequence < fact.Id.CommitSequence &&
                fact.Id.CommitSequence < resumption.Id.CommitSequence && ReadVehicle(fact).Id == stopped.Id);
        }

        if (scenario == "destination_invalid")
        {
            var redirect = Assert.Single(facts, fact => fact.Type == FleetModule.RedirectedFact && IsExecutionOrder(fact, recoveredOrder));
            var retarget = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierRetargetedFact);
            Assert.Equal(retarget.Id.CommitSequence, redirect.Id.CommitSequence);
            Assert.Equal("BufferSlot", moves[1].Payload.GetProperty("to").GetProperty("kind").GetString());
            Assert.Equal("buffer", terminal.Destination.Owner);
        }

        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("completed", summary.RootElement.GetProperty("status").GetString());
        if (scenario == "cancel_timeout")
        {
            Assert.Single(facts, fact => fact.Type == FleetModule.CancelledFact && IsExecutionOrder(fact, "order-a"));
            Assert.DoesNotContain(facts, fact => fact.Type == MaterialModule.CarrierMovedFact &&
                fact.Payload.GetProperty("carrier").GetProperty("value").GetString() == "foup-a");
            var cancelled = Assert.Single(summary.RootElement.GetProperty("orders").EnumerateArray(),
                order => order.GetProperty("orderId").GetString() == "order-a");
            Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task ALoadedFaultWithoutCorrectiveInputRetainsTrackAndCarrier()
    {
        using var fixture = new IntegrationFixture();
        var yaml = File.ReadAllText(ScenarioPath("loaded_oht_fault"));
        var clearFaultAt = yaml.IndexOf("  - id: clear-fault", StringComparison.Ordinal);
        var path = fixture.Write("without-corrective-input.yaml", yaml[..clearFaultAt]);
        var journal = fixture.At("still-faulted.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3a-run", path, journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("recoveryRequired", summary.RootElement.GetProperty("status").GetString());
        var stopped = Assert.Single(summary.RootElement.GetProperty("vehicles").EnumerateArray(),
            vehicle => vehicle.GetProperty("id").GetString() == "oht-a");
        Assert.Equal(JsonValueKind.Null, stopped.GetProperty("node").ValueKind);
        Assert.Equal("stock-to-a", stopped.GetProperty("segment").GetString());
        Assert.Equal("Faulted", stopped.GetProperty("health").GetString());
        var facts = ReadFacts(journal);
        var actualMove = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("carrier").GetProperty("value").GetString() == "foup-a");
        Assert.Equal("oht-a", actualMove.Payload.GetProperty("to").GetProperty("owner").GetString());
        Assert.DoesNotContain(facts, fact => fact.Type == FleetModule.CompletedFact && IsExecutionOrder(fact, "order-a"));
        Assert.Contains(facts, fact => fact.Type == FleetModule.CompletedFact && IsExecutionOrder(fact, "order-b"));
    }

    private static JournalFact[] ReadFacts(string path) =>
        JsonlJournal.Read(path).Entries.SelectMany(entry => entry.Record.Facts).ToArray();

    private static bool IsExecutionOrder(JournalFact fact, string order) =>
        fact.Payload.TryGetProperty("execution", out var work) && work.ValueKind == JsonValueKind.Object &&
        work.GetProperty("demand").GetProperty("orderId").GetString() == order;

    private static FleetVehicle ReadVehicle(JournalFact fact) =>
        CanonicalJson.Deserialize<FleetVehicle>(fact.Payload.GetProperty("vehicle"));

    private static string ScenarioPath(string scenario) => Path.Combine(IntegrationFixture.RepositoryRoot, "configs", "scenarios",
        $"gate3a_{scenario}.yaml");
}
