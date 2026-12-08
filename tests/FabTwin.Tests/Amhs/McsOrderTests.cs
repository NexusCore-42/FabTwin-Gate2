using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Simulation;
using Xunit;
using static FabTwin.Tests.Amhs.FleetAssignmentTests;

namespace FabTwin.Tests.Amhs;

public sealed class McsOrderTests
{
    [Fact]
    public void CompletionRequiresActualDeliveryAndTheCommittedE84Release()
    {
        var test = new Fixture(true, [new("oht", "west")]);
        var demand = Demand("order", First, StockA, PortA);
        test.Submit("request", McsCommands.Request, demand, 1, correlationId: "shipment-a");

        test.Engine.RunUntil(new(1));
        var order = Assert.Single(test.Orders.Orders);
        var execution = Assert.Single(test.State.Executions);
        Assert.Equal(TransportOrderStatus.Assigned, order.Status);
        Assert.Equal(execution.Id, order.ExecutionId);
        Assert.NotEqual(order.OrderId, order.ExecutionId);
        Assert.Equal(order.OrderId, execution.Demand.OrderId);
        Assert.Equal("shipment-a", order.CorrelationId);
        Assert.Equal(new SimTime(1), order.RequestedAt);
        Assert.Contains(test.ExecutionCommit("request").Facts, fact => fact.Type == FleetModule.RequestedFact);

        test.Engine.RunUntil(new(11));
        Assert.Equal(TransportOrderStatus.PickingUp, Assert.Single(test.Orders.Orders).Status);
        Assert.Equal(StockA, test.Ledger.FindCarrier(First)!.Location);
        test.Engine.RunUntil(new(13));
        Assert.Equal(TransportOrderStatus.InTransit, Assert.Single(test.Orders.Orders).Status);
        Assert.Equal(CarrierLocationKind.Oht, test.Ledger.FindCarrier(First)!.Location.Kind);
        test.Engine.RunUntil(new(23));
        Assert.Equal(TransportOrderStatus.Delivering, Assert.Single(test.Orders.Orders).Status);
        Assert.Equal(CarrierLocationKind.Oht, test.Ledger.FindCarrier(First)!.Location.Kind);

        test.Engine.RunUntil(new(25));
        var physicallyDelivered = Assert.Single(test.Orders.Orders);
        Assert.Equal(PortA, test.Ledger.FindCarrier(First)!.Location);
        Assert.Equal(execution.ReservationId, Assert.Single(test.Ledger.CarrierReservations).ReservationId);
        Assert.Equal(execution.ReservationId, Port(test).ReservationId);
        Assert.True(Port(test).TransferConfirmed);
        Assert.False(physicallyDelivered.LastProgress?.CustodyConfirmed);
        Assert.Equal(TransportOrderStatus.Delivering, physicallyDelivered.Status);
        Assert.Null(physicallyDelivered.FinishedAt);

        test.Engine.RunUntil(new(30));
        var completed = Assert.Single(test.Orders.Orders);
        Assert.Equal(TransportOrderStatus.Completed, completed.Status);
        Assert.True(completed.LastProgress?.CustodyConfirmed);
        Assert.Equal(new SimTime(30), completed.FinishedAt);
        Assert.Equal(PortA, completed.Destination);
        Assert.Equal(PortA, test.Ledger.FindCarrier(First)!.Location);
        Assert.Null(Port(test).ReservationId);
        Assert.Empty(test.Ledger.CarrierReservations);
        var physicalCommit = Assert.Single(test.Records, record => record.Facts.Any(fact => fact.Type == FleetModule.CompletedFact));
        Assert.Contains(physicalCommit.Facts, fact => fact.Type == MaterialModule.CarrierReleasedFact);
        Assert.Contains(physicalCommit.Facts, fact => fact.Type == "E84PortChanged");
        var orderFacts = test.Records.SelectMany(record => record.Facts).Where(fact => fact.Module == "mcs").ToArray();
        Assert.All(orderFacts, fact => Assert.Equal("shipment-a", fact.CorrelationId));
        Assert.Equal([TransportOrderStatus.Requested, TransportOrderStatus.Accepted, TransportOrderStatus.WaitingForResources,
                TransportOrderStatus.Assigned, TransportOrderStatus.PickingUp, TransportOrderStatus.InTransit,
                TransportOrderStatus.Delivering, TransportOrderStatus.Completed],
            orderFacts.Select(fact => CanonicalJson.Deserialize<TransportOrder>(fact.Payload).Status).Distinct().ToArray());
        Assert.True(physicalCommit.CommitSequence < orderFacts[^1].Id.CommitSequence);
        Assert.Equal(physicalCommit.Facts[0].OccurredAt, orderFacts[^1].OccurredAt);
        test.AssertReplay();
    }

    [Fact]
    public void DuplicateOrderIdAndSecondActiveOrderForTheCarrierPublishNoChanges()
    {
        var test = new Fixture(true, [new("oht-a", "north"), new("oht-b", "south")]);
        test.Submit("create", McsCommands.Request, Demand("original", First, StockA, PortA), 1);
        test.Submit("duplicate", McsCommands.Request, Demand("original", Second, StockB, PortB), 1);
        test.Submit("reuse-carrier", McsCommands.Request, Demand("conflict", First, StockA, PortB), 1);
        test.Engine.RunUntil(new(1));

        Assert.Equal(CommitOutcome.Applied, test.ExecutionCommit("create").Outcome);
        foreach (string rejectedId in new[] { "duplicate", "reuse-carrier" })
        {
            var rejection = test.ExecutionCommit(rejectedId);
            Assert.Equal(CommitOutcome.Rejected, rejection.Outcome);
            Assert.Empty(rejection.Facts);
        }
        Assert.Equal("original", Assert.Single(test.Orders.Orders).OrderId);
        Assert.Equal("original", Assert.Single(test.State.Executions).Demand.OrderId);
        Assert.Equal(First, Assert.Single(test.Ledger.CarrierReservations).Carrier);
        test.AssertReplay();
    }

    [Fact]
    public void DuplicateStaleAndUnconfirmedEvidenceCannotCompleteOrRegressAnOrder()
    {
        var test = new EvidenceFixture();
        test.Report(2, Phase(TransportPhase.Assigned, 1));
        test.Report(3, Phase(TransportPhase.InTransit, 3));
        test.Engine.RunUntil(new(3));
        var underway = test.Order;
        Assert.Equal(TransportOrderStatus.InTransit, underway.Status);

        test.Report(4, Phase(TransportPhase.Assigned, 2));
        test.Report(5, Phase(TransportPhase.InTransit, 3));
        test.Report(6, Phase(TransportPhase.Assigned, 99, execution: "unrelated"));
        test.Report(7, Phase(TransportPhase.Delivering, 4) with { ReservationId = "old-token" });
        test.Report(8, Phase(TransportPhase.Completed, 4));
        test.Report(9, Phase(TransportPhase.Completed, 4, confirmed: true) with { Destination = PortB });
        test.Engine.RunUntil(new(9));
        Assert.Equal(underway.Status, test.Order.Status);
        Assert.Equal(underway.Version, test.Order.Version);
        Assert.Equal(underway.LastProgress, test.Order.LastProgress);

        var completion = Phase(TransportPhase.Completed, 4, confirmed: true);
        test.Report(10, completion);
        test.Report(11, completion);
        test.Engine.RunUntil(new(11));
        Assert.Equal(TransportOrderStatus.Completed, test.Order.Status);
        Assert.Equal(underway.Version + 1, test.Order.Version);
        Assert.Equal(new SimTime(10), test.Order.FinishedAt);
        test.AssertReplay();
    }

    [Fact]
    public void AnAuthorizedReplacementExecutionRetainsOrderIdentityAndRejectsRetiredAttempts()
    {
        var test = new EvidenceFixture();
        test.Report(2, Phase(TransportPhase.InTransit, 3));
        test.Report(3, Phase(TransportPhase.RecoveryRequired, 4));
        test.Report(4, Phase(TransportPhase.Assigned, 1, execution: "replacement"));
        test.Report(5, Phase(TransportPhase.RecoveryRequired, 2, execution: "replacement"));
        test.Engine.RunUntil(new(5));

        var recovering = test.Order;
        Assert.Equal("order", recovering.OrderId);
        Assert.Equal("replacement", recovering.ExecutionId);
        Assert.Equal("first-execution", Assert.Single(recovering.RetiredExecutions));
        Assert.Equal(TransportOrderStatus.RecoveryRequired, recovering.Status);

        test.Report(6, Phase(TransportPhase.Assigned, 100));
        test.Report(7, Phase(TransportPhase.Completed, 101, confirmed: true));
        test.Engine.RunUntil(new(7));
        Assert.Equal(recovering.Version, test.Order.Version);
        Assert.Equal(recovering.ExecutionId, test.Order.ExecutionId);
        Assert.Equal(recovering.Status, test.Order.Status);
        test.AssertReplay();
    }

    private static LoadPortState Port(Fixture test) =>
        test.Equipment.LoadPorts.Single(port => port.Definition.Id.Value == PortA.Owner);

    private static TransportDemand Demand(string order, CarrierId carrier, CarrierLocation source, CarrierLocation destination) =>
        new(order, carrier, source, destination, 0, new(100), new(2), new(2), new(5));

    private static TransportProgress Phase(TransportPhase phase, long version, bool confirmed = false,
        string execution = "first-execution") =>
        new("order", execution, $"lease/{execution}", phase, version, PortA, confirmed);

    private sealed class EvidenceFixture
    {
        private readonly Journal _journal = new("mcs-evidence-test");
        private readonly Reducer _reducer;

        public SimulationEngine Engine { get; }
        public TransportOrder Order => Assert.Single(CanonicalJson.Deserialize<McsState>(
            Engine.GetCheckpoint().State.Get(McsModule.StateKey)!.Value).Orders);

        public EvidenceFixture()
        {
            var port = new EvidencePort();
            var mcs = new McsModule(port);
            _reducer = new(port, mcs);
            var handlers = mcs.Handlers.ToDictionary();
            handlers.Add(EvidencePort.Command, port);
            var manifest = new RunManifest(1, CanonicalJson.Hash("mcs-evidence"), CanonicalJson.Hash(SimulationState.Empty),
                SimulationEngine.KernelVersion, SimulationEngine.RandomAlgorithm, 74, "us", 1000, 100);
            Engine = new SimulationEngine(manifest, _journal, handlers, _reducer, dispatchPlanners: [mcs]);
            Submit("create", McsCommands.Request, Demand("order", First, StockA, PortA), 1);
        }

        public void Report(long time, TransportProgress progress) =>
            Submit($"evidence-{time}", EvidencePort.Command, progress, time);

        public void AssertReplay() =>
            Assert.Equal(CanonicalJson.Hash(Engine.GetCheckpoint()),
                CanonicalJson.Hash(SimulationReplay.Restore(null, _journal.Records, _reducer)));

        private void Submit<T>(string id, string type, T body, long time) => Engine.Submit(new(id, type, 1, "test", "test",
            new(time), EventPhase.Domain, CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(body))));
    }

    private sealed class EvidencePort : ITransportExecutionPort, ICommandHandler, IStateReducer
    {
        public const string Command = "test.progress";

        public string? RequestTransport(TransportDemand demand, IReadView view, ITransitionDraft draft) => null;

        public TransportProgress? ReadProgress(IReadView view, string orderId) =>
            view.Get(Key(orderId)) is { } payload ? CanonicalJson.Deserialize<TransportProgress>(payload) : null;

        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
        {
            var progress = CanonicalJson.Deserialize<TransportProgress>(command.Payload);
            draft.Publish(new("TestProgress", 1, progress.OrderId, "evidence", command.Payload));
        }

        public SimulationState Apply(FabTwin.Contracts.Fact fact, SimulationState state) =>
            fact.Module == "evidence" ? state.Set(Key(fact.Subject), fact.Payload) : state;

        private static string Key(string orderId) => $"test/evidence/{orderId}";
    }

    private sealed class Reducer(EvidencePort evidence, McsModule mcs) : IStateReducer
    {
        public SimulationState Apply(FabTwin.Contracts.Fact fact, SimulationState state) =>
            mcs.Apply(fact, evidence.Apply(fact, state));
    }
}
