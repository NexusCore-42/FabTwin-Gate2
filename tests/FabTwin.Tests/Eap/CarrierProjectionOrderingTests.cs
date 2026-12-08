using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Simulation;
using Xunit;

namespace FabTwin.Tests.Eap;

public sealed class CarrierProjectionOrderingTests
{
    private static readonly EquipmentId Tool = new("etch");
    private static readonly LoadPortId Port = new("in");
    private static readonly CarrierId Carrier = new("foup");

    [Fact]
    public void OlderVerificationAtSameVirtualTimeCannotReplaceANewerVerification()
    {
        var sim = new Fixture();
        sim.Report("verified", Observe(17, observedAt: 8) with { CarrierVerified = true, SlotMapVerified = true }, arrival: 10);
        sim.Report("unverified", Observe(16, observedAt: 8), arrival: 11);
        var state = sim.Run();
        var port = Assert.Single(state.Carriers);
        Assert.Equal(17, port.SourceStateVersion);
        Assert.True(port.SlotMapVerified);
    }

    [Fact]
    public void LateArrivalDoesNotRestoreAFormerCarrier()
    {
        var sim = new Fixture();
        sim.Report("departure", Observe(20, observedAt: 8) with { Carrier = null }, arrival: 10);
        sim.Report("delayed-arrival", Observe(19, observedAt: 5), arrival: 11);
        Assert.Null(Assert.Single(sim.Run().Carriers).Carrier);
    }

    [Fact]
    public void DuplicateMessageAndDuplicateSourceVersionAreIdempotent()
    {
        var sim = new Fixture();
        var original = Observe(17, observedAt: 8);
        sim.Report("dock", original, arrival: 10);
        sim.Report("dock", original, arrival: 11);
        sim.Report("other-envelope", original with { ObservedAt = new(9) }, arrival: 12);
        var state = sim.Run();
        Assert.Equal(original, Assert.Single(state.Carriers));
        Assert.Equal(["dock", "other-envelope"], state.ReportsSeen.ToArray());
    }

    [Fact]
    public void SameTimeDelayedArrivalCannotResurrectADepartedCarrier()
    {
        var sim = new Fixture();
        sim.Report("arrival", Observe(22, observedAt: 8), arrival: 9);
        sim.Report("departure", Observe(23, observedAt: 8) with { Carrier = null }, arrival: 10);
        sim.Report("other-arrival-envelope", Observe(22, observedAt: 8), arrival: 11);
        sim.Report("unversioned-arrival", Observe(null, observedAt: 8), arrival: 12);
        var port = Assert.Single(sim.Run().Carriers);
        Assert.Equal(23, port.SourceStateVersion);
        Assert.Null(port.Carrier);
    }

    [Fact]
    public void UnversionedHistoryRetainsItsOriginalTimestampOrdering()
    {
        var sim = new Fixture();
        sim.Report("arrive", Observe(null, observedAt: 7), arrival: 9);
        sim.Report("leave", Observe(null, observedAt: 7) with { Carrier = null }, arrival: 10);
        sim.Report("older", Observe(null, observedAt: 6), arrival: 11);
        Assert.Null(Assert.Single(sim.Run().Carriers).Carrier);
    }

    private static CarrierObservation Observe(long? version, long observedAt) =>
        new(Tool, Port, Carrier, null, false, false, false, true, new(observedAt), SourceStateVersion: version);

    private sealed class Fixture
    {
        private const string QueueReport = "test.queue-report";
        private readonly Journal _journal = new();
        private readonly EapModule _eap = new(new UnusedDevice());
        private readonly SimulationEngine _engine;
        private int _number;

        public Fixture()
        {
            var manifest = new RunManifest(1, CanonicalJson.Hash("carrier-projection-ordering"),
                CanonicalJson.Hash(SimulationState.Empty), SimulationEngine.KernelVersion,
                SimulationEngine.RandomAlgorithm, 1, SimulationEngine.TimeUnit, 100, 20);
            var handlers = _eap.Handlers.ToDictionary();
            handlers.Add(QueueReport, new ReportHandler());
            _engine = new SimulationEngine(manifest, _journal, handlers, _eap);
            _engine.Submit(new("setup", EapModule.Configure, 1, EapModule.StateKey, "test", default,
                EventPhase.Completion, Encode(new EapLink(default, new(8), false))));
        }

        public void Report(string messageId, CarrierObservation observation, long arrival) =>
            _engine.Submit(new($"report-input-{++_number}", QueueReport, 1, EapModule.StateKey, "test",
                new(arrival), EventPhase.Domain, Encode(new EquipmentNotification(messageId, Carrier: observation))));

        public EapState Run()
        {
            _engine.RunUntil(new(30));
            var checkpoint = _engine.GetCheckpoint();
            var replay = SimulationReplay.Restore(null, _journal.Records, _eap);
            Assert.Equal(CanonicalJson.Hash(checkpoint), CanonicalJson.Hash(replay));
            return CanonicalJson.Deserialize<EapState>(checkpoint.State.Get(EapModule.StateKey)!.Value);
        }

        private sealed class ReportHandler : ICommandHandler
        {
            public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft) =>
                draft.ScheduleAfter(command with { CommandId = $"{command.CommandId}/delivery", Type = "eap.report" }, default);
        }
    }

    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));

    private sealed class UnusedDevice : IEquipmentCommunicationEndpoint
    {
        public EquipmentResponse Exchange(EquipmentRequest request, IReadView view, ITransitionDraft draft) =>
            throw new InvalidOperationException("The test injects observations without sending device requests.");
    }

    private sealed class Journal : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash("carrier-projection-ordering"));
        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            return Position = new(record.CommitSequence, CanonicalJson.Hash(record));
        }
    }
}
