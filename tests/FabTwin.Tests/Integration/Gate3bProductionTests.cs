using System.Text;
using System.Text.Json;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class Gate3bProductionTests
{
    private static readonly string SingleLot = Path.Combine(IntegrationFixture.RepositoryRoot,
        "scenarios", "acceptance", "gate3b_single_lot.yaml");

    [Fact]
    public async Task EachWaferIsProcessedAndReturnedBeforeOutboundCustodySettlesTheVisit()
    {
        using var fixture = new IntegrationFixture();
        var journal = fixture.At("production.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", SingleLot, journal);
        run.AssertSuccess();
        Assert.Equal(run, await IntegrationFixture.RunAsync("gate3b-replay", journal));
        var facts = Facts(journal);
        var completion = Assert.Single(facts, fact => fact.Type == MesModule.VisitCompletedFact);
        var visit = CanonicalJson.Deserialize<OperationVisit>(completion.Payload);
        var proof = Assert.IsType<VisitCompletion>(visit.Completion);
        var lot = Assert.Single(Gate3bScenarioConfiguration.Load(SingleLot).Lots);
        Assert.Equal(lot.Wafers.AsEnumerable(), proof.ProcessedWafers.AsEnumerable());
        Assert.Equal(visit.ProcessJobId, proof.ProcessJobId);
        Assert.Equal(visit.ControlJobId, proof.ControlJobId);
        var finishedWork = facts.Where(fact => fact.Type == EquipmentFacts.ProcessingCompleted).ToArray();
        Assert.Equal(lot.Wafers.Length, finishedWork.Length);
        Assert.Equal(finishedWork.Select(fact => ReadCompletedWork(fact).OperationId), proof.ProcessingRuns);
        Assert.Equal(lot.Wafers.AsEnumerable(), finishedWork.Select(fact => Assert.Single(ReadCompletedWork(fact).Wafers)));
        Assert.All(finishedWork, fact => Assert.Equal(proof.RecipeId, ReadCompletedWork(fact).RecipeId));

        var transactions = facts.Where(fact => fact.Type == "HostRequestSent")
            .Select(fact => CanonicalJson.Deserialize<HostTransaction>(fact.Payload).Request).ToArray();
        Assert.Equal(new[] { EquipmentServices.VerifyCarrier, EquipmentServices.VerifySlots, EquipmentServices.CarrierAccess,
            EquipmentServices.CreateProcessJob, EquipmentServices.CreateControlJob, EquipmentServices.StartControlJob,
            EquipmentServices.CarrierAccess }, transactions.Select(item => item.Service));
        Assert.False(transactions[^1].Payload.GetProperty("granted").GetBoolean());

        var unloading = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("from").GetProperty("kind").GetString() == nameof(CarrierLocationKind.LoadPort));
        Assert.All(finishedWork, fact => Assert.True(fact.Id.CommitSequence < unloading.Id.CommitSequence));
        var actualDelivery = Assert.Single(facts, fact => fact.Type == MaterialModule.CarrierMovedFact &&
            fact.Payload.GetProperty("to").GetProperty("kind").GetString() == nameof(CarrierLocationKind.StockerSlot));
        var outbound = Assert.Single(facts, fact => fact.Type == McsModule.ProgressedFact &&
            CanonicalJson.Deserialize<TransportOrder>(fact.Payload) is { Status: TransportOrderStatus.Completed } order &&
            order.OrderId == visit.OutboundOrderId);
        Assert.True(unloading.Id.CommitSequence < actualDelivery.Id.CommitSequence);
        Assert.True(actualDelivery.Id.CommitSequence < outbound.Id.CommitSequence);
        Assert.True(outbound.Id.CommitSequence < completion.Id.CommitSequence);
        Assert.Equal(completion.Id.CommitSequence, Assert.Single(facts, fact => fact.Type == MesModule.LotCompletedFact).Id.CommitSequence);
    }

    [Fact]
    public async Task ChamberFaultResumesRemainingWorkAndRejectsTheOldCompletion()
    {
        using var fixture = new IntegrationFixture();
        var originalJournal = fixture.At("nominal.jsonl");
        (await IntegrationFixture.RunAsync("gate3b-run", SingleLot, originalJournal)).AssertSuccess();
        var start = Facts(originalJournal).First(fact => fact.Type == EquipmentFacts.ProcessingStarted);
        var work = CanonicalJson.Deserialize<ChamberChanged>(start.Payload).Chamber.Work!;
        var interruptedAt = start.OccurredAt.Microseconds + 1;
        var recoverAt = work.Due.Microseconds + 4;
        var fault = new SetFault(new EquipmentId(start.Subject), CanonicalJson.Deserialize<ChamberChanged>(start.Payload).Chamber.Definition.Id,
            "test-chamber-fault");
        var config = WithFaults(fixture, interruptedAt, recoverAt, fault);
        var journal = fixture.At("resumed.jsonl");
        var result = await IntegrationFixture.RunAsync("gate3b-run", config, journal);
        result.AssertSuccess();
        var commits = Commits(journal);
        var facts = commits.SelectMany(record => record.Facts).ToArray();
        var pause = Assert.Single(facts, fact => fact.Type == EquipmentFacts.WorkPaused);
        var resume = Assert.Single(facts, fact => fact.Type == EquipmentFacts.WorkResumed);
        var paused = CanonicalJson.Deserialize<ChamberChanged>(pause.Payload).Chamber.Work!;
        var resumed = CanonicalJson.Deserialize<ChamberChanged>(resume.Payload).Chamber.Work!;
        Assert.True(paused.IsPaused);
        Assert.Equal(work.Due.Microseconds - interruptedAt, paused.Remaining.Microseconds);
        Assert.False(resumed.IsPaused);
        Assert.Equal(recoverAt + paused.Remaining.Microseconds, resumed.Due.Microseconds);
        var stale = Assert.Single(commits, commit => commit.Trigger?.Command is { Type: EquipmentCommands.Finish } command &&
            CanonicalJson.Deserialize<FinishChamberWork>(command.Payload) is { } timer &&
            timer.OperationId == work.OperationId && timer.Version == work.Version);
        Assert.Equal(CommitOutcome.Rejected, stale.Outcome);
        Assert.Empty(stale.Facts);
        var finished = Assert.Single(facts, fact => fact.Type == EquipmentFacts.ProcessingCompleted &&
            ReadCompletedWork(fact).OperationId == work.OperationId);
        Assert.Equal(resumed.Due, finished.OccurredAt);
        Assert.Single(facts, fact => fact.Type == MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task DuplicateLinkDeliveryDoesNotCreateExtraJobsRunsOrVisits()
    {
        using var fixture = new IntegrationFixture();
        var path = fixture.Write("link-duplicates.yaml", File.ReadAllText(SingleLot)
            .Replace("\"duplicateMessages\":false", "\"duplicateMessages\":true", StringComparison.Ordinal));
        var journal = fixture.At("link-duplicates.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", path, journal);
        run.AssertSuccess();
        var commits = Commits(journal);
        Assert.Contains(commits.Where(commit => commit.Trigger?.Command.Type == "eap.receive")
            .GroupBy(commit => CanonicalJson.Hash(commit.Trigger!.Command.Payload)), duplicate => duplicate.Count() > 1);
        var facts = commits.SelectMany(record => record.Facts).ToArray();
        Assert.Equal(2, facts.Count(fact => fact.Type == "DeviceJobCreated"));
        Assert.Equal(2, facts.Count(fact => fact.Type == EquipmentFacts.ProcessingCompleted));
        Assert.Single(facts, fact => fact.Type == MesModule.VisitCompletedFact);
        Assert.Single(facts, fact => fact.Type == MesModule.LotCompletedFact);
    }

    [Fact]
    public async Task MissingSlotVerificationReceiptHoldsTheVisitWithCarrierAtThePort()
    {
        using var fixture = new IntegrationFixture();
        var lot = Assert.Single(Gate3bScenarioConfiguration.Load(SingleLot).Lots);
        var requestId = $"host/{MesModule.VisitIdentity(lot, 0, 1)}/{VisitState.VerifyingSlots}";
        var path = fixture.Write("missing-slots-reply.yaml", File.ReadAllText(SingleLot)
            .Replace("\"duplicateMessages\":false", $"\"duplicateMessages\":false,\"dropResponseFor\":\"{requestId}\"", StringComparison.Ordinal));
        var journal = fixture.At("missing-slots-reply.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", path, journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        var root = summary.RootElement;
        Assert.Equal("waitingForExternalInput", root.GetProperty("status").GetString());
        var visit = CanonicalJson.Deserialize<OperationVisit>(Assert.Single(root.GetProperty("visits").EnumerateArray()));
        Assert.Equal(VisitState.Held, visit.Status);
        Assert.Null(visit.ProcessJobId);
        var carrier = Assert.Single(root.GetProperty("custody").EnumerateArray(),
            item => item.GetProperty("id").GetProperty("value").GetString() == lot.Carrier.Value);
        var position = CanonicalJson.Deserialize<CarrierLocation>(carrier.GetProperty("location"));
        Assert.Equal(CarrierLocationKind.LoadPort, position.Kind);
        Assert.Equal(visit.Port!.Value.Value, position.Owner);
        var facts = Facts(journal);
        Assert.Single(facts, fact => fact.Type == "HostRequestTimedOut" && fact.Payload.GetRawText().Contains(requestId, StringComparison.Ordinal));
        Assert.DoesNotContain(facts, fact => fact.Type is "DeviceJobCreated" or EquipmentFacts.ProcessingCompleted or MesModule.VisitCompletedFact);
    }

    [Theory]
    [InlineData(EquipmentServices.VerifySlots, "Slot map mismatch.")]
    [InlineData(EquipmentServices.CreateProcessJob, "Process material does not match the carrier slot map.")]
    public async Task APhysicalWaferChangeAfterTheRequestRejectsSlotMapOrProcessJob(string service, string reason)
    {
        using var fixture = new IntegrationFixture();
        var scenario = File.ReadAllText(SingleLot).Replace("\"delay\":{\"microseconds\":1}",
            "\"delay\":{\"microseconds\":3}", StringComparison.Ordinal);
        var nominal = fixture.Write("slow-link.yaml", scenario);
        var originalJournal = fixture.At("slow-link.jsonl");
        (await IntegrationFixture.RunAsync("gate3b-run", nominal, originalJournal)).AssertSuccess();
        var sent = Assert.Single(Facts(originalJournal), fact => fact.Type == "HostRequestSent" &&
            CanonicalJson.Deserialize<HostTransaction>(fact.Payload).Request.Service == service);
        var request = CanonicalJson.Deserialize<HostTransaction>(sent.Payload).Request;
        var lot = Assert.Single(Gate3bScenarioConfiguration.Load(nominal).Lots);
        var transfer = new TransferWafer(request.Equipment, new RobotId("robot-a"), 1, lot.Wafers[0],
            new(WaferLocationKind.CarrierSlot, lot.Carrier.Value, string.Empty, 5),
            new(WaferLocationKind.ChamberSlot, request.Equipment.Value, "ch-a", 1));
        var config = WithExternalCommand(fixture, scenario, "changed-material", sent.OccurredAt.Microseconds + 1,
            EquipmentCommands.BeginTransfer, request.Equipment.Value, transfer);
        var journal = fixture.At("changed-material.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", config, journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        var visit = CanonicalJson.Deserialize<OperationVisit>(Assert.Single(summary.RootElement.GetProperty("visits").EnumerateArray()));
        Assert.Equal(VisitState.Held, visit.Status);
        Assert.Equal(reason, visit.Reason);
        var facts = Facts(journal);
        Assert.Single(facts, fact => fact.Type == EquipmentFacts.WaferTransferCompleted);
        Assert.DoesNotContain(facts, fact => fact.Type is "DeviceJobCreated" or EquipmentFacts.ProcessingCompleted or MesModule.VisitCompletedFact);
    }

    [Fact]
    public async Task HostAbortWithOnlyOneWaferProcessedHoldsProductionWithoutAnOutboundOrder()
    {
        using var fixture = new IntegrationFixture();
        var originalJournal = fixture.At("nominal.jsonl");
        (await IntegrationFixture.RunAsync("gate3b-run", SingleLot, originalJournal)).AssertSuccess();
        var originalFacts = Facts(originalJournal);
        var visit = CanonicalJson.Deserialize<OperationVisit>(Assert.Single(originalFacts, item => item.Type == MesModule.VisitCompletedFact).Payload);
        var firstWafer = originalFacts.First(fact => fact.Type == EquipmentFacts.ProcessingCompleted);
        var request = new EquipmentRequest("operator-abort", visit.Equipment!.Value, EquipmentServices.AbortControlJob,
            CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(new ControlJobRequest(visit.ControlJobId!))));
        var config = WithExternalCommand(fixture, File.ReadAllText(SingleLot), "operator-abort",
            firstWafer.OccurredAt.Microseconds + 1, EapModule.Send, EapModule.StateKey, request);
        var journal = fixture.At("partial-processing.jsonl");
        var run = await IntegrationFixture.RunAsync("gate3b-run", config, journal);
        Assert.True(run.ExitCode == 4, run.StandardError + run.StandardOutput);
        using var summary = JsonDocument.Parse(run.StandardOutput);
        var actual = CanonicalJson.Deserialize<OperationVisit>(Assert.Single(summary.RootElement.GetProperty("visits").EnumerateArray()));
        Assert.Equal(VisitState.Held, actual.Status);
        Assert.Null(actual.OutboundOrderId);
        Assert.Null(actual.Completion);
        Assert.Equal(3, summary.RootElement.GetProperty("waferCount").GetInt32());
        var facts = Facts(journal);
        Assert.Single(facts, fact => fact.Type == EquipmentFacts.ProcessingCompleted);
        Assert.DoesNotContain(facts, fact => fact.Type is MesModule.VisitCompletedFact or MesModule.LotCompletedFact);
    }

    private static string WithExternalCommand<T>(IntegrationFixture fixture, string scenario, string id, long at,
        string type, string target, T payload)
    {
        var body = Encoding.UTF8.GetString(CanonicalJson.Serialize(payload));
        var commands = FormattableString.Invariant($"""
            commands:
              - id: {id}
                atMicroseconds: {at}
                phase: domain
                type: {type}
                target: {target}
                payload: {body}
            """);
        return fixture.Write(id + ".yaml", scenario.Replace("commands: []", commands, StringComparison.Ordinal));
    }

    private static string WithFaults(IntegrationFixture fixture, long interruptedAt, long recoverAt, SetFault fault)
    {
        var payload = Encoding.UTF8.GetString(CanonicalJson.Serialize(fault));
        var commands = FormattableString.Invariant($"""
            commands:
              - id: fault-chamber
                atMicroseconds: {interruptedAt}
                phase: availability
                type: {EquipmentCommands.Fault}
                target: {fault.Equipment.Value}
                payload: {payload}
              - id: restore-chamber
                atMicroseconds: {recoverAt}
                phase: availability
                type: {EquipmentCommands.Recover}
                target: {fault.Equipment.Value}
                payload: {payload}
            """);
        return fixture.Write("chamber-interruption.yaml",
            File.ReadAllText(SingleLot).Replace("commands: []", commands, StringComparison.Ordinal));
    }

    private static ChamberWork ReadCompletedWork(Fact fact) => CanonicalJson.Deserialize<ChamberChanged>(fact.Payload).CompletedWork!;
    private static CommitRecord[] Commits(string journal) => JsonlJournal.Read(journal).Entries.Select(entry => entry.Record).ToArray();
    private static Fact[] Facts(string journal) => Commits(journal).SelectMany(record => record.Facts).ToArray();
}
