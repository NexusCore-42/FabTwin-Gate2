using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;
using JournalFact = FabTwin.Contracts.Fact;

namespace FabTwin.Tests.Cim;

public sealed class MesLifecycleTests
{
    private static readonly CarrierId First = new("carrier-a");
    private static readonly CarrierId Second = new("carrier-b");
    private static readonly WaferId FirstWafer = new("wafer-a1");
    private static readonly WaferId SecondWafer = new("wafer-a2");
    private static readonly WaferId ForeignWafer = new("wafer-b1");
    private static readonly CarrierLocation FirstHome = new(CarrierLocationKind.StockerSlot, "stock", 1);
    private static readonly CarrierLocation SecondHome = new(CarrierLocationKind.StockerSlot, "stock", 2);
    private static readonly CarrierLocation Vehicle = new(CarrierLocationKind.Oht, "oht", 1);
    private static readonly CarrierLocation Buffer = new(CarrierLocationKind.BufferSlot, "buffer", 1);

    [Theory]
    [InlineData("route")]
    [InlineData("revision")]
    [InlineData("product")]
    [InlineData("missing-wafer")]
    [InlineData("foreign-wafer")]
    [InlineData("duplicate-wafer")]
    public void AdmissionRejectsUnqualifiedRouteAndNonAuthoritativeMembership(string scenario)
    {
        var test = new Fixture();
        var lot = ValidLot();
        var invalid = scenario switch
        {
            "route" => lot with { RouteId = "unconfigured-route" },
            "revision" => lot with { RouteRevision = 2 },
            "product" => lot with { Product = "unqualified-product" },
            "missing-wafer" => lot with { Wafers = [FirstWafer] },
            "foreign-wafer" => lot with { Wafers = [FirstWafer, ForeignWafer] },
            "duplicate-wafer" => lot with { Wafers = [FirstWafer, FirstWafer] },
            _ => throw new InvalidOperationException("Unknown test variant.")
        };
        test.Submit("invalid-admit", MesCommands.Admit, invalid, 1);
        test.Engine.RunUntil(new(8));

        var rejection = test.Execution("invalid-admit");
        Assert.Equal(CommitOutcome.Rejected, rejection.Outcome);
        Assert.Empty(rejection.Facts);
        Assert.Empty(rejection.Added);
        Assert.Empty(test.State.Lots);
        Assert.Equal(3, test.Ledger.Wafers.Length);
        Assert.Equal(FirstHome, test.Ledger.FindCarrier(First)!.Location);
        test.AssertReplay();
    }

    [Fact]
    public void DuplicateLotIdAndActiveCarrierClaimAreRejectedWithoutChangingCustody()
    {
        var test = new Fixture();
        test.Submit("original", MesCommands.Admit, ValidLot(), 1);
        test.Submit("duplicate-id", MesCommands.Admit,
            ValidLot() with { Carrier = Second, Wafers = [ForeignWafer] }, 2);
        test.Submit("duplicate-carrier", MesCommands.Admit, ValidLot() with { Id = "lot-b" }, 3);
        test.Engine.RunUntil(new(4));

        var only = Assert.Single(test.State.Lots);
        Assert.Equal("lot-a", only.Definition.Id);
        Assert.Equal(FirstHome, only.Home);
        Assert.Equal(CommitOutcome.Rejected, test.Execution("duplicate-id").Outcome);
        Assert.Equal(CommitOutcome.Rejected, test.Execution("duplicate-carrier").Outcome);
        Assert.Equal(FirstHome, test.Ledger.FindCarrier(First)!.Location);
        Assert.Equal(SecondHome, test.Ledger.FindCarrier(Second)!.Location);
        test.AssertReplay();
    }

    [Fact]
    public void VirtualReleaseOccursAtConfiguredTimeExactlyOnce()
    {
        var test = new Fixture();
        test.Submit("admit", MesCommands.Admit, ValidLot(), 1);
        test.Submit("early-release", MesCommands.Release, new LotAction("lot-a"), 3);
        test.Engine.RunUntil(new(5));
        var before = Assert.Single(test.State.Lots);
        Assert.Null(before.ReleasedAt);
        Assert.Equal(CommitOutcome.Rejected, test.Execution("early-release").Outcome);

        test.Engine.RunUntil(new(6));
        var released = Assert.Single(test.State.Lots);
        Assert.Equal("Released", released.Status.ToString());
        Assert.Equal(new SimTime(6), released.ReleasedAt);
        Assert.True(before.Version < released.Version);

        test.Submit("repeat-release", MesCommands.Release, new LotAction("lot-a"), 7);
        test.Engine.RunUntil(new(7));
        Assert.Equal(CommitOutcome.Rejected, test.Execution("repeat-release").Outcome);
        Assert.Equal(released.Version, Assert.Single(test.State.Lots).Version);
        test.AssertReplay();
    }

    [Fact]
    public void HoldRejectsIllegalOrStaleActionsAndPreservesOriginalRelease()
    {
        var test = new Fixture();
        test.Submit("admit", MesCommands.Admit, ValidLot(), 1);
        test.Engine.RunUntil(new(6));
        var original = Assert.Single(test.State.Lots);
        test.Submit("not-held", MesCommands.ReleaseHold, new LotAction("lot-a", original.Version), 7);
        test.Submit("hold", MesCommands.Hold, new LotAction("lot-a", original.Version, "Engineering review"), 8);
        test.Engine.RunUntil(new(8));
        var held = Assert.Single(test.State.Lots);
        Assert.Equal(CommitOutcome.Rejected, test.Execution("not-held").Outcome);
        Assert.Equal("Held", held.Status.ToString());
        Assert.True(held.Version > original.Version);

        test.Submit("stale-release", MesCommands.ReleaseHold, new LotAction("lot-a", original.Version), 9);
        test.Submit("clear-hold", MesCommands.ReleaseHold, new LotAction("lot-a", held.Version), 10);
        test.Engine.RunUntil(new(10));
        var resumed = Assert.Single(test.State.Lots);
        Assert.Equal(CommitOutcome.Rejected, test.Execution("stale-release").Outcome);
        Assert.Empty(test.Execution("stale-release").Facts);
        Assert.Equal("Released", resumed.Status.ToString());
        Assert.Equal(original.ReleasedAt, resumed.ReleasedAt);
        Assert.True(resumed.Version > held.Version);
        test.AssertReplay();
    }

    [Fact]
    public void CancelledLotCannotBeReleasedOrHeldAndItsWafersRemainInLegalCustody()
    {
        var test = new Fixture();
        test.Submit("admit", MesCommands.Admit, ValidLot(), 1);
        test.Engine.RunUntil(new(2));
        var admitted = Assert.Single(test.State.Lots);
        test.Submit("cancel", MesCommands.Cancel, new LotAction("lot-a", admitted.Version, "Withdrawn"), 3);
        test.Submit("release-terminal", MesCommands.Release, new LotAction("lot-a"), 7);
        test.Submit("hold-terminal", MesCommands.Hold, new LotAction("lot-a", Reason: "Late action"), 8);
        test.Engine.RunUntil(new(8));

        var terminal = Assert.Single(test.State.Lots);
        Assert.Equal("Cancelled", terminal.Status.ToString());
        Assert.Null(terminal.ReleasedAt);
        Assert.Equal(CommitOutcome.Rejected, test.Execution("release-terminal").Outcome);
        Assert.Equal(CommitOutcome.Rejected, test.Execution("hold-terminal").Outcome);
        Assert.Equal(FirstHome, test.Ledger.FindCarrier(First)!.Location);
        Assert.Equal(new[] { FirstWafer, SecondWafer }, test.Ledger.ReadSlotMap(First)!.Occupied.Select(item => item.Wafer));
        test.AssertReplay();
    }

    [Fact]
    public void CancellationCannotFinalizeAnOutboundCarrierWithAnActiveCustodyLease()
    {
        var test = new Fixture();
        test.Submit("admit", MesCommands.Admit, ValidLot(), 1);
        test.Submit("reserve", Fixture.ReserveCarrierCommand,
            new CarrierReservation("external-custody", First, FirstHome, Vehicle, Buffer), 2);
        test.Submit("pickup", Fixture.PickUpCommand, "external-custody", 3);
        test.Submit("unsafe-cancel", MesCommands.Cancel, new LotAction("lot-a", Reason: "Still in transport"), 4);
        test.Engine.RunUntil(new(4));

        Assert.Equal(CommitOutcome.Rejected, test.Execution("unsafe-cancel").Outcome);
        Assert.NotEqual("Cancelled", Assert.Single(test.State.Lots).Status.ToString());
        Assert.Equal(Vehicle, test.Ledger.FindCarrier(First)!.Location);
        Assert.Equal("external-custody", Assert.Single(test.Ledger.CarrierReservations).ReservationId);
        test.AssertReplay();
    }

    internal static LotDefinition ValidLot() =>
        new("lot-a", "product-a", "route-a", 1, 4, new(6), First, [FirstWafer, SecondWafer]);

    internal static LotDefinition SecondLot() =>
        ValidLot() with { Id = "lot-b", Carrier = Second, Wafers = [ForeignWafer] };

    internal sealed class Fixture
    {
        internal const string ReserveCarrierCommand = "test.reserve-carrier";
        internal const string PickUpCommand = "test.pick-up";
        internal const string ResourceChangeCommand = "test.dispatch-resource";
        private readonly Journal _journal = new();
        private readonly Reducer _reducer;

        public SimulationEngine Engine { get; }
        public MesState State => Read<MesState>(MesModule.StateKey);
        public MaterialState Ledger => Read<MaterialState>(MaterialModule.StateKey);

        public Fixture(bool withPlanner = false, params OperationDefinition[] operations)
            : this(withPlanner, null, [], operations)
        {
        }

        public Fixture(bool withPlanner, IDispatchResources? resources, ProductionTool[] tools,
            params OperationDefinition[] operations)
        {
            var material = new MaterialModule();
            var mes = new MesModule(material, resources);
            var handlers = material.Handlers.Concat(mes.Handlers)
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            handlers.Add(ReserveCarrierCommand, new ReserveCarrier(material));
            handlers.Add(PickUpCommand, new PickUp(material));
            if (resources is ICommandHandler changes)
                handlers.Add(ResourceChangeCommand, changes);
            _reducer = new(material, mes, resources as IStateReducer);
            var manifest = new RunManifest(SimulationEngine.SchemaVersion, CanonicalJson.Hash("mes-lifecycle"),
                CanonicalJson.Hash(SimulationState.Empty), SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm,
                641, SimulationEngine.TimeUnit, 1_000, 50);
            Engine = new SimulationEngine(manifest, _journal, handlers, _reducer,
                dispatchPlanners: withPlanner ? [mes] : null);
            Submit("material", MaterialModule.SeedCommand, new MaterialSeed(
                [new(First, 25, FirstHome), new(Second, 25, SecondHome)],
                [new(FirstWafer, new(WaferLocationKind.CarrierSlot, First.Value, "", 1)),
                    new(SecondWafer, new(WaferLocationKind.CarrierSlot, First.Value, "", 4)),
                    new(ForeignWafer, new(WaferLocationKind.CarrierSlot, Second.Value, "", 1))], [],
                [FirstHome, SecondHome, Vehicle, Buffer]), 0, EventPhase.Completion);
            var route = new RouteDefinition("route-a", 1, ["product-a"],
                operations.Length == 0 ? [new("op-01", "etch", "etch-a")] : [.. operations]);
            Submit("mes", MesCommands.Configure, new ConfigureMes([route], tools.Length == 0 ? null : [.. tools]),
                0, EventPhase.Completion);
        }

        public void Submit<T>(string id, string type, T body, long at, EventPhase phase = EventPhase.Domain) =>
            Engine.Submit(new(id, type, 1, MesModule.StateKey, "test", new(at), phase,
                CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(body))));

        public CommitRecord Execution(string id) =>
            _journal.Records.Single(record => record.Trigger?.Command.CommandId == id);

        public IReadOnlyList<CommitRecord> Records => _journal.Records;

        public void AssertReplay() => Assert.Equal(CanonicalJson.Hash(Engine.GetCheckpoint()),
            CanonicalJson.Hash(SimulationReplay.Restore(null, _journal.Records, _reducer)));

        private T Read<T>(string key) => CanonicalJson.Deserialize<T>(Engine.GetCheckpoint().State.Get(key)!.Value);
    }

    private sealed class ReserveCarrier(MaterialModule material) : ICommandHandler
    {
        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
        {
            var lease = CanonicalJson.Deserialize<CarrierReservation>(command.Payload);
            if (material.ReserveCarrier(view, draft, lease) is { } rejection)
                draft.Reject(rejection);
        }
    }

    private sealed class PickUp(MaterialModule material) : ICommandHandler
    {
        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
        {
            var token = CanonicalJson.Deserialize<string>(command.Payload);
            if (material.MoveReservedCarrier(view, draft, token, First, FirstHome, Vehicle) is { } rejection)
                draft.Reject(rejection);
        }
    }

    private sealed class Reducer(MaterialModule material, MesModule mes, IStateReducer? resources) : IStateReducer
    {
        public SimulationState Apply(JournalFact fact, SimulationState state)
        {
            var next = mes.Apply(fact, material.Apply(fact, state));
            return resources is null ? next : resources.Apply(fact, next);
        }
    }

    private sealed class Journal : ICommitJournal
    {
        public List<CommitRecord> Records { get; } = [];
        public JournalPosition Position { get; private set; } = new(0, CanonicalJson.Hash("mes-lifecycle"));

        public JournalPosition Append(CommitRecord record)
        {
            Records.Add(record);
            return Position = new(record.CommitSequence, CanonicalJson.Hash(record));
        }
    }
}
