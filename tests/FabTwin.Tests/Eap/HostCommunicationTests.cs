using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;
using Fact = FabTwin.Contracts.Fact;

namespace FabTwin.Tests.Eap;

public sealed class HostCommunicationTests
{
    private static readonly EquipmentId Tool = new("tool");
    private static readonly LoadPortId Port = new("port");
    private static readonly CarrierId Carrier = new("carrier");
    private static readonly WaferId Wafer = new("wafer");
    private static readonly WaferId OtherWafer = new("other-wafer");
    private static readonly RobotId Robot = new("arm");
    private static readonly WaferLocation Slot = new(WaferLocationKind.CarrierSlot, Carrier.Value, "", 3);
    private static readonly WaferLocation Buffer = new(WaferLocationKind.BufferSlot, Tool.Value, "buffer", 1);

    [Xunit.Fact]
    public void VerificationRequiresIdentityAndAnExactSlotMapBeforeGrantingAccess()
    {
        var test = new Fixture();
        test.Send("read", EquipmentServices.ReadCarrier, new CarrierPortQuery(Port), 1);
        test.Send("wrong-id", EquipmentServices.VerifyCarrier, new VerifyCarrierId(Port, new("other")), 7);
        test.Send("id", EquipmentServices.VerifyCarrier, new VerifyCarrierId(Port, Carrier), 13);
        test.Send("wrong-slots", EquipmentServices.VerifySlots, new VerifySlotMap(Port, [2]), 19);
        test.Send("premature-access", EquipmentServices.CarrierAccess, new SetCarrierAccess(Port, true), 25);
        test.Send("slots", EquipmentServices.VerifySlots, new VerifySlotMap(Port, [3]), 31);
        test.Send("access", EquipmentServices.CarrierAccess, new SetCarrierAccess(Port, true), 37);
        test.Engine.RunUntil(new(3));
        Assert.Empty(test.Host.Carriers);
        Assert.Equal(HostRequestState.Pending, test.Transaction("read").State);
        test.Engine.RunUntil(new(6));
        Assert.Equal(Carrier, Assert.Single(test.Host.Carriers).Carrier);
        test.Engine.RunUntil(new(50));
        Assert.Equal(HostRequestState.Rejected, test.Transaction("wrong-id").State);
        Assert.Equal(HostRequestState.Rejected, test.Transaction("wrong-slots").State);
        Assert.Equal(HostRequestState.Rejected, test.Transaction("premature-access").State);
        Assert.Equal(HostRequestState.Accepted, test.Transaction("access").State);
        Assert.True(Assert.Single(test.Host.Carriers).AccessGranted);
        Assert.Equal(7, test.Records.SelectMany(record => record.Facts).Count(fact => fact.Type == "HostResponseReceived"));
        test.AssertReplay();
    }

    [Xunit.Fact]
    public void EquipmentStampsCarrierResponsesWithTheirSourceBatchVersion()
    {
        var test = new Fixture();
        test.Send("verified", EquipmentServices.VerifyCarrier, new VerifyCarrierId(Port, Carrier), 1);
        test.Send("wrong", EquipmentServices.VerifyCarrier, new VerifyCarrierId(Port, new("other")), 1);
        test.Engine.RunUntil(new(15));

        var verified = test.Transaction("verified").Response!.Observation!.Carrier!;
        var wrong = test.Transaction("wrong").Response!.Observation!.Carrier!;
        Assert.Equal(verified.ObservedAt, wrong.ObservedAt);
        var verificationBatches = test.Records.Where(record =>
            record.Facts.Any(fact => fact.Type == "DeviceCarrierVerificationChanged")).ToArray();
        Assert.Equal(2, verificationBatches.Length);
        Assert.Equal(verificationBatches[0].StateVersion, verified.SourceStateVersion);
        Assert.Equal(verificationBatches[1].StateVersion, wrong.SourceStateVersion);
        Assert.False(Assert.Single(test.Host.Carriers).CarrierVerified);
        test.AssertReplay();
    }

    [Xunit.Fact]
    public void DroppedResponseCanBeRecoveredThroughASeparateQuery()
    {
        var test = new Fixture(dropResponseFor: "lost");
        test.Send("lost", EquipmentServices.VerifyCarrier, new VerifyCarrierId(Port, Carrier), 1);
        test.Engine.RunUntil(new(10));
        Assert.Empty(test.Host.Carriers);
        Assert.Equal(HostRequestState.TimedOut, test.Transaction("lost").State);
        test.Send("sync", EquipmentServices.ReadCarrier, new CarrierPortQuery(Port), 11);
        test.Engine.RunUntil(new(20));
        Assert.True(Assert.Single(test.Host.Carriers).CarrierVerified);
        test.AssertReplay();
    }

    [Xunit.Fact]
    public void EquipmentLocationCanLeadItsHostProjectionAndHistoryRemainsConserved()
    {
        var test = new Fixture();
        test.Send("initial", EquipmentServices.LocateWafer, new WaferLocationQuery(Wafer), 1);
        test.Submit("transfer", EquipmentCommands.BeginTransfer, new TransferWafer(Tool, Robot, 1, Wafer, Slot, Buffer), 8);
        test.Engine.RunUntil(new(9));
        Assert.Equal(WaferLocationKind.RobotEndEffector, Assert.Single(test.Material.Wafers).Location.Kind);
        Assert.Equal(Slot, Assert.Single(test.Host.Wafers).Location);
        test.Engine.RunUntil(new(20));
        Assert.Equal(Buffer, Assert.Single(test.Host.Wafers).Location);
        Assert.Equal(Buffer, Assert.Single(test.Material.Wafers).Location);
        Assert.Equal([WaferLocationKind.RobotEndEffector, WaferLocationKind.BufferSlot],
            test.Host.SubstrateHistory.Select(item => item.Location.Kind).ToArray());
        Assert.Equal(2, test.Host.ReportsSeen.Length);
        test.AssertReplay();
    }

    [Xunit.Fact]
    public void ControlJobRunsItsProcessJobsInConfiguredOrderAndReturnsBothWafers()
    {
        var test = new Fixture(twoWafers: true);
        VerifyMaterial(test);
        test.Send("p1", EquipmentServices.CreateProcessJob, new CreateProcessJob("pj1", Carrier, "recipe", [OtherWafer]), 17);
        test.Send("p2", EquipmentServices.CreateProcessJob, new CreateProcessJob("pj2", Carrier, "recipe", [Wafer]), 22);
        test.Send("control", EquipmentServices.CreateControlJob, new CreateControlJob("cj", Carrier, ["pj2", "pj1"]), 27);
        test.Send("start", EquipmentServices.StartControlJob, new ControlJobRequest("cj"), 32);
        test.Send("repeat-start", EquipmentServices.StartControlJob, new ControlJobRequest("cj"), 70);
        test.Engine.RunUntil(new(90));
        var result = Assert.Single(test.Host.Jobs);
        Assert.Equal(ControlJobStatus.Completed, result.Status);
        Assert.Equal(["pj2", "pj1"], result.ProcessJobs.Select(job => job.JobId).ToArray());
        Assert.All(result.ProcessJobs, job => Assert.Equal(ProcessJobStatus.Completed, job.Status));
        Assert.All(test.Material.Wafers, wafer => Assert.Equal(WaferLocationKind.CarrierSlot, wafer.Location.Kind));
        Assert.Equal(2, test.Records.SelectMany(record => record.Facts).Count(fact => fact.Type == EquipmentFacts.ProcessingCompleted));
        Assert.Equal(HostRequestState.Rejected, test.Transaction("repeat-start").State);
        test.AssertReplay();
    }

    [Xunit.Fact]
    public void FaultAfterPartialProcessingFailsJobAndDoesNotInventWaferReturn()
    {
        var test = new Fixture(twoWafers: true);
        VerifyMaterial(test);
        test.Send("process", EquipmentServices.CreateProcessJob, new CreateProcessJob("pj", Carrier, "recipe", [Wafer, OtherWafer]), 17);
        test.Send("control", EquipmentServices.CreateControlJob, new CreateControlJob("cj", Carrier, ["pj"]), 22);
        test.Send("start", EquipmentServices.StartControlJob, new ControlJobRequest("cj"), 30);
        test.Submit("fault", EquipmentCommands.Fault, new SetFault(Tool, new("chamber"), "coolant"), 51);
        test.Submit("repair", EquipmentCommands.Recover, new SetFault(Tool, new("chamber"), "coolant"), 55);
        test.Engine.RunUntil(new(80));
        var result = Assert.Single(test.Host.Jobs);
        Assert.Equal(ControlJobStatus.Failed, result.Status);
        Assert.Equal(Wafer, Assert.Single(Assert.Single(result.ProcessJobs).Processed));
        Assert.Equal(Slot, test.Material.FindWafer(Wafer)!.Location);
        Assert.Equal(WaferLocationKind.ChamberSlot, test.Material.FindWafer(OtherWafer)!.Location.Kind);
        Assert.Single(test.Records.SelectMany(record => record.Facts), fact => fact.Type == EquipmentFacts.ProcessingCompleted);
        test.AssertReplay();
    }

    [Xunit.Fact]
    public void JobsRejectInvalidMaterialUnknownRecipesAndDuplicateIdentifiers()
    {
        var test = new Fixture(twoWafers: true);
        VerifyMaterial(test);
        test.Send("recipe", EquipmentServices.CreateProcessJob, new CreateProcessJob("p0", Carrier, "wrong", [Wafer]), 17);
        test.Send("material", EquipmentServices.CreateProcessJob, new CreateProcessJob("p0", Carrier, "recipe", [new("missing")]), 22);
        test.Send("okay", EquipmentServices.CreateProcessJob, new CreateProcessJob("p0", Carrier, "recipe", [Wafer]), 27);
        test.Send("duplicate", EquipmentServices.CreateProcessJob, new CreateProcessJob("p0", Carrier, "recipe", [Wafer]), 32);
        test.Send("queue", EquipmentServices.CreateControlJob, new CreateControlJob("cj", Carrier, ["p0"]), 37);
        test.Send("abort", EquipmentServices.AbortControlJob, new ControlJobRequest("cj"), 42);
        test.Send("start-aborted", EquipmentServices.StartControlJob, new ControlJobRequest("cj"), 47);
        test.Engine.RunUntil(new(60));
        foreach (var id in new[] { "recipe", "material", "duplicate", "start-aborted" })
            Assert.Equal(HostRequestState.Rejected, test.Transaction(id).State);
        Assert.Equal(ControlJobStatus.Aborted, Assert.Single(test.Host.Jobs).Status);
        Assert.All(test.Material.Wafers, wafer => Assert.Equal(WaferLocationKind.CarrierSlot, wafer.Location.Kind));
        test.AssertReplay();
    }

    private static void VerifyMaterial(Fixture test)
    {
        test.Send("id", EquipmentServices.VerifyCarrier, new VerifyCarrierId(Port, Carrier), 1);
        test.Send("slots", EquipmentServices.VerifySlots, new VerifySlotMap(Port, [3, 8]), 6);
        test.Send("access", EquipmentServices.CarrierAccess, new SetCarrierAccess(Port, true), 11);
    }

    private sealed class Fixture
    {
        private readonly Journal _journal = new();
        private readonly Reducer _reducer;
        public SimulationEngine Engine { get; }
        public List<CommitRecord> Records => _journal.Records;
        public EapState Host => Read<EapState>(EapModule.StateKey);
        public MaterialState Material => Read<MaterialState>(MaterialModule.StateKey);

        public Fixture(string? dropResponseFor = null, bool twoWafers = false)
        {
            var material = new MaterialModule();
            var equipment = new EquipmentModule(material, new EapReportLink());
            var eap = new EapModule(equipment);
            _reducer = new(material, new EquipmentReducer(), eap);
            var handlers = material.Handlers.Concat(equipment.Handlers).Concat(eap.Handlers)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var manifest = new RunManifest(1, CanonicalJson.Hash("host-communication"), CanonicalJson.Hash(SimulationState.Empty),
                SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm, 74, "us", 1000, 100);
            Engine = new SimulationEngine(manifest, _journal, handlers, _reducer);
            var carrierPosition = new CarrierLocation(CarrierLocationKind.LoadPort, Port.Value, 1);
            var wafers = new List<WaferRecord> { new(Wafer, Slot) };
            if (twoWafers)
                wafers.Add(new(OtherWafer, Slot with { Slot = 8 }));
            Submit("seed", MaterialModule.SeedCommand, new MaterialSeed(
                [new CarrierRecord(Carrier, 25, carrierPosition)], [.. wafers],
                [Buffer, new WaferLocation(WaferLocationKind.RobotEndEffector, Tool.Value, Robot.Value, 1),
                    new WaferLocation(WaferLocationKind.ChamberSlot, Tool.Value, "chamber", 1)], [carrierPosition]),
                0, EventPhase.Completion);
            Submit("tool", EquipmentCommands.Configure,
                new EquipmentDefinition(Tool, [new ChamberDefinition(new("chamber"), 1, [new("recipe", new(1), new(2))])],
                    [new LoadPortDefinition(Port)], [new RobotDefinition(Robot, 1, new(5))],
                    [new PositionModuleDefinition("buffer", WaferLocationKind.BufferSlot, 1)], ["recipe"]), 0, EventPhase.Completion);
            Submit("link", EapModule.Configure, new EapLink(new(2), new(8), true, dropResponseFor), 0, EventPhase.Completion);
        }

        public HostTransaction Transaction(string id) => Host.Transactions.Single(item => item.Request.RequestId == id);
        public void Send<T>(string id, string service, T payload, long time) =>
            Submit(id, EapModule.Send, new EquipmentRequest(id, Tool, service, Encode(payload)), time);
        public void Submit<T>(string id, string type, T payload, long time, EventPhase phase = EventPhase.Domain) =>
            Engine.Submit(new(id, type, 1, "test", "test", new(time), phase, Encode(payload)));

        public void AssertReplay()
        {
            var restored = SimulationReplay.Restore(null, Records, _reducer);
            Assert.Equal(CanonicalJson.Hash(Engine.GetCheckpoint()), CanonicalJson.Hash(restored));
        }

        private T Read<T>(string key) => CanonicalJson.Deserialize<T>(Engine.GetCheckpoint().State.Get(key)!.Value);
    }

    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));

    private sealed class Reducer(MaterialModule material, EquipmentReducer equipment, EapModule eap) : IStateReducer
    {
        public SimulationState Apply(Fact fact, SimulationState state) => eap.Apply(fact, equipment.Apply(fact, material.Apply(fact, state)));
    }

    private sealed class Journal : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash("host-communication"));
        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            return Position = new(record.CommitSequence, CanonicalJson.Hash(record));
        }
    }
}
