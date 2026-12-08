using System.Text;
using System.Text.Json;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3bArrivalTests
{
    [Fact]
    public async Task MesCreatesInboundAndWaitsForMcsAndPhysicalPortProofBeforeArrival()
    {
        using var fixture = new IntegrationFixture();
        var journal = fixture.At("arrival.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", PathToFixture(), journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3b-replay", journal));
        var entries = JsonlJournal.Read(journal).Entries;
        var facts = entries.SelectMany(entry => entry.Record.Facts).ToArray();
        var arrival = Assert.Single(facts, fact => fact.Type == MesModule.VisitChangedFact &&
            CanonicalJson.Deserialize<OperationVisit>(fact.Payload).Status == VisitState.Arrived);
        var visit = CanonicalJson.Deserialize<OperationVisit>(arrival.Payload);
        var request = Assert.Single(entries, entry => entry.Record.Trigger?.Command.Type == McsCommands.Request).Record.Trigger!.Command;
        Assert.Equal("mes", request.Source);
        Assert.NotNull(request.CausationId);
        Assert.Equal(visit.Id, request.CorrelationId);
        var delivery = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("to").GetProperty("kind").GetString() == nameof(CarrierLocationKind.LoadPort));
        var proof = Assert.Single(facts, fact => fact.Type == McsModule.ProgressedFact &&
            CanonicalJson.Deserialize<TransportOrder>(fact.Payload).Status == TransportOrderStatus.Completed);
        var completedOrder = CanonicalJson.Deserialize<TransportOrder>(proof.Payload);
        Assert.True(delivery.Id.CommitSequence < proof.Id.CommitSequence);
        Assert.True(proof.Id.CommitSequence < arrival.Id.CommitSequence);
        Assert.Equal(completedOrder.OrderId, visit.InboundOrderId);
        Assert.Equal(completedOrder.Version, visit.InboundOrderVersion);
        var inbound = Assert.Single(visit.TransportHistory);
        Assert.Equal(completedOrder.ExecutionId, inbound.ExecutionId);
        Assert.DoesNotContain(facts, fact => fact.Type == EquipmentFacts.ProcessingCompleted ||
            fact.Type == MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task DestinationInvalidationLeavesActualCarrierInTransitWithNoFalseArrival()
    {
        using var fixture = new IntegrationFixture();
        var slot = new CarrierLocation(CarrierLocationKind.LoadPort, "lp-a", 1);
        var path = fixture.Write("disabled-port.yaml", WithCommand("disable-port", 8, "availability", "fleet.endpoint",
            "amhs/fleet", new { location = slot, available = false }));
        var journal = fixture.At("disabled-port.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", path, journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("recoveryRequired", summary.RootElement.GetProperty("status").GetString());
        var visit = ReadOnlyVisit(summary);
        Assert.Equal(VisitState.AwaitingInbound, visit.Status);
        Assert.Null(visit.InboundOrderVersion);
        var actual = Assert.Single(summary.RootElement.GetProperty("custody").EnumerateArray(),
            record => record.GetProperty("id").GetProperty("value").GetString() == "foup-a");
        Assert.Equal("Oht", actual.GetProperty("location").GetProperty("kind").GetString());
        Assert.DoesNotContain(JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts),
            fact => fact.Type == EquipmentFacts.ProcessingCompleted);
    }

    [Fact]
    public async Task PrePickupExternalCancellationHoldsProductionAndLeavesCarrierAtItsSource()
    {
        using var fixture = new IntegrationFixture();
        var lot = Assert.Single(Gate3bScenarioConfiguration.Load(PathToFixture()).Lots);
        var order = MesModule.VisitIdentity(lot, 0, 1) + "/in";
        var path = fixture.Write("cancelled-inbound.yaml", WithCommand("cancel-inbound", 6, "domain", McsCommands.Cancel,
            "cim/mcs", new TransportInterventionRequest(order, Reason: "Transport withdrawn before pickup")));
        var journal = fixture.At("cancelled-inbound.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", path, journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        Assert.Equal("waitingForExternalInput", summary.RootElement.GetProperty("status").GetString());
        Assert.Equal(VisitState.Held, ReadOnlyVisit(summary).Status);
        Assert.Equal("Held", Assert.Single(summary.RootElement.GetProperty("lots").EnumerateArray()).GetProperty("status").GetString());
        Assert.Equal("Cancelled", Assert.Single(summary.RootElement.GetProperty("orders").EnumerateArray()).GetProperty("status").GetString());
        Assert.DoesNotContain(JsonlJournal.Read(journal).Entries.SelectMany(entry => entry.Record.Facts),
            fact => fact.Type == MaterialModule.CarrierMovedFact);
    }

    [Theory]
    [InlineData("mes.advance")]
    [InlineData("mes.open-visit")]
    [InlineData("mes.admit")]
    public async Task ProductionConfigurationRejectsExogenousInternalMesCommands(string command)
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.Write("external-internal.yaml", WithCommand("internal", 1, "domain", command, "cim/mes", new { }));
        var journal = fixture.At("unexpected.jsonl");
        var result = await IntegrationFixture.RunAsync("gate3b-run", path, journal);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("internal timer", result.StandardError, StringComparison.Ordinal);
        Assert.False(File.Exists(journal));
    }

    private static OperationVisit ReadOnlyVisit(JsonDocument summary) =>
        CanonicalJson.Deserialize<OperationVisit>(Assert.Single(summary.RootElement.GetProperty("visits").EnumerateArray()));

    private static string WithCommand<T>(string id, long at, string phase, string type, string target, T payload)
    {
        var command = FormattableString.Invariant($"commands:\n  - id: {id}\n    atMicroseconds: {at}\n    phase: {phase}\n    type: {type}\n    target: {target}\n") +
            $"    payload: {Encoding.UTF8.GetString(CanonicalJson.Serialize(payload))}";
        return File.ReadAllText(PathToFixture()).Replace("commands: []", command, StringComparison.Ordinal);
    }

    private static string PathToFixture() =>
        Path.Combine(IntegrationFixture.RepositoryRoot, "tests", "FabTwin.Tests", "Fixtures", "gate3b_arrival.yaml");
}
