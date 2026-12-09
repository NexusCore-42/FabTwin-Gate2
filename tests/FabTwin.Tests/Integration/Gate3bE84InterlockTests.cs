using System.Text.Json;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3bE84InterlockTests
{
    [Fact]
    public async Task ARegrantedE87AccessBeforeE84PrepareKeepsTheCarrierAtTheTool()
    {
        using var fixture = new IntegrationFixture();
        var baseline = Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3b_single_lot.yaml");
        var secondStocker = """
              - kind: StockerSlot
                owner: stock
                slot: 2
                node: stock-node
            carriers:
            """;
        // The unrelated FOUP occupies a vehicle during production. The outbound vehicle
        // has to approach the tool, leaving time for an exogenous access request.
        var inputs = """
            commands:
              - id: reposition-vehicle
                atMicroseconds: 32
                phase: domain
                type: mcs.request
                target: cim/mcs
                payload: {"orderId":"park-other-carrier","carrier":{"value":"foup-b"},"source":{"kind":"BufferSlot","owner":"buffer","slot":1},"destination":{"kind":"StockerSlot","owner":"stock","slot":2},"priority":5,"timeout":{"microseconds":100},"pickupDelay":{"microseconds":2},"dockDelay":{"microseconds":2},"completionDelay":{"microseconds":2}}
              - id: grant-access-before-unload
                atMicroseconds: 67
                phase: domain
                type: eap.send
                target: eap/host
                payload: {"requestId":"operator-grants-access","equipment":{"value":"etch-a"},"service":"carrier.access","payload":{"port":{"value":"lp-a"},"granted":true}}
            """;
        var config = fixture.Write("access-regranted.yaml", File.ReadAllText(baseline)
            .Replace("initialNode: buffer-node", "initialNode: port-b-node", StringComparison.Ordinal)
            .Replace("carriers:", secondStocker, StringComparison.Ordinal)
            .Replace("commands: []", inputs, StringComparison.Ordinal));
        var journal = fixture.At("access-regranted.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", config, journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        using var parsed = JsonDocument.Parse(run.StandardOutput);
        var root = parsed.RootElement;
        Assert.Equal("recoveryRequired", root.GetProperty("status").GetString());
        var visit = CanonicalJson.Deserialize<OperationVisit>(Assert.Single(root.GetProperty("visits").EnumerateArray()));
        Assert.Equal(VisitState.AwaitingOutbound, visit.Status);
        var carrier = Assert.Single(root.GetProperty("custody").EnumerateArray(),
            item => item.GetProperty("id").GetProperty("value").GetString() == "foup-a");
        Assert.Equal(new CarrierLocation(CarrierLocationKind.LoadPort, "lp-a", 1),
            CanonicalJson.Deserialize<CarrierLocation>(carrier.GetProperty("location")));

        var commits = JsonlJournal.Read(journal).Entries.Select(entry => entry.Record).ToArray();
        var request = Assert.Single(commits, record => record.Trigger?.Command is { Type: McsCommands.Request } command &&
            command.Payload.GetProperty("orderId").GetString() == visit.OutboundOrderId);
        var access = Assert.Single(commits, record => record.Trigger?.Command is { Type: "eap.deliver" } command &&
            command.Payload.GetProperty("requestId").GetString() == "operator-grants-access");
        Assert.True(request.CommitSequence < access.CommitSequence);
        Assert.Contains(access.Facts, fact => fact.Type == "DeviceCarrierVerificationChanged" &&
            fact.Payload.GetProperty("accessGranted").GetBoolean());
        var laterFacts = commits.Where(record => record.CommitSequence > access.CommitSequence).SelectMany(record => record.Facts);
        Assert.DoesNotContain(laterFacts, fact => fact.Type is MesModule.VisitCompletedFact or MesModule.LotCompletedFact ||
            fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("from").GetProperty("kind").GetString() == nameof(CarrierLocationKind.LoadPort));
        var order = Assert.Single(root.GetProperty("orders").EnumerateArray(),
            item => item.GetProperty("orderId").GetString() == visit.OutboundOrderId);
        Assert.Equal("RecoveryRequired", order.GetProperty("status").GetString());
    }
}
