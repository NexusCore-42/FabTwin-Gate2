using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using Xunit;

namespace FabTwin.Tests.Cim;

public sealed class OperationVisitTests
{
    private static readonly OperationDefinition EtchFirst = new("etch-01", "ETCH", "etch-a");
    private static readonly OperationDefinition EtchAgain = new("etch-02", "ETCH", "etch-a");

    [Fact]
    public void ReleasedLotsOpenOneDistinctReadyVisitPerLotThroughTheDispatchBarrier()
    {
        var test = new MesLifecycleTests.Fixture(true, EtchFirst, EtchAgain);
        var lotA = MesLifecycleTests.ValidLot();
        var lotB = MesLifecycleTests.SecondLot();
        // Ingress is deliberately reversed. The planner orders lots with the same release instant by ID.
        test.Submit("admit-b", MesCommands.Admit, lotB, 1);
        test.Submit("admit-a", MesCommands.Admit, lotA, 1);
        test.Engine.RunUntil(new(5));
        Assert.Empty(test.State.Visits);
        test.Engine.RunUntil(new(30));

        Assert.Equal(new[] { "lot-a", "lot-b" }, test.State.Visits.Select(visit => visit.LotId));
        foreach (var lot in test.State.Lots)
        {
            var visit = Assert.Single(test.State.Visits, item => item.LotId == lot.Definition.Id);
            Assert.Equal(visit.Id, lot.CurrentVisitId);
            Assert.Equal(MesModule.VisitIdentity(lot.Definition, 0, 1), visit.Id);
            Assert.Equal(LotState.WaitingDispatch, lot.Status);
            Assert.Equal(EtchFirst.Id, visit.OperationId);
            Assert.Equal(VisitState.Ready, visit.Status);
            Assert.Equal(new SimTime(6), visit.ReadySince);
        }
        Assert.Equal(2, test.Records.SelectMany(record => record.Facts).Count(fact => fact.Type == MesModule.VisitCreatedFact));
        test.AssertReplay();
    }

    [Fact]
    public void AHoldAtTheReleaseInstantPreventsAVisitUntilTheHoldClears()
    {
        var test = new MesLifecycleTests.Fixture(true, EtchFirst, EtchAgain);
        var lot = MesLifecycleTests.ValidLot();
        test.Submit("admit", MesCommands.Admit, lot, 1);
        test.Submit("hold", MesCommands.Hold, new LotAction(lot.Id, Reason: "Gate check"), 6);
        test.Engine.RunUntil(new(6));
        Assert.Equal(LotState.Held, Assert.Single(test.State.Lots).Status);
        Assert.Empty(test.State.Visits);

        test.Submit("clear-hold", MesCommands.ReleaseHold, new LotAction(lot.Id), 7);
        test.Engine.RunUntil(new(20));
        var visit = Assert.Single(test.State.Visits);
        Assert.Equal(new SimTime(7), visit.ReadySince);
        Assert.Equal(1, visit.Attempt);
        Assert.Equal(0, visit.Index);
        test.AssertReplay();
    }

    [Fact]
    public void ReentryIndexAttemptRevisionAndLotIdentityKeepVisitsDistinct()
    {
        Assert.Equal(EtchFirst.EquipmentGroup, EtchAgain.EquipmentGroup);
        var lot = MesLifecycleTests.ValidLot();
        var first = MesModule.VisitIdentity(lot, 0, 1);
        var otherIdentities = new[]
        {
            MesModule.VisitIdentity(lot, 1, 1),
            MesModule.VisitIdentity(lot, 0, 2),
            MesModule.VisitIdentity(lot with { RouteRevision = 2 }, 0, 1),
            MesModule.VisitIdentity(MesLifecycleTests.SecondLot(), 0, 1)
        };
        Assert.Equal(first, MesModule.VisitIdentity(lot, 0, 1));
        Assert.Equal(5, otherIdentities.Append(first).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("foreign-visit", false)]
    [InlineData("stale-lot-cursor", false)]
    [InlineData("foreign-control-job", false)]
    [InlineData("stale-control-job-version", false)]
    [InlineData("foreign-outbound-order", false)]
    [InlineData("unloaded-to-wrong-slot", false)]
    [InlineData("partially-processed", false)]
    [InlineData("foreign-wafer", false)]
    [InlineData("duplicate-processing-run", false)]
    [InlineData("processing-only", false)]
    public void CompletionRequiresExactCurrentRelationshipWaferCoverageAndUnload(string variant, bool accepted)
    {
        var definition = MesLifecycleTests.ValidLot();
        CarrierLocation home = new(CarrierLocationKind.StockerSlot, "stock", 1);
        EquipmentId device = new("etch-1");
        var id = MesModule.VisitIdentity(definition, 0, 1);
        var lot = new ProductionLot(definition, home, LotState.InProduction, 5,
            new SimTime(6), CurrentVisitId: id);
        var visit = new OperationVisit(id, definition.Id, 1, EtchFirst.Id, 0, 1,
            new SimTime(6), VisitState.AwaitingOutbound, 14, device, new LoadPortId("port"),
            InboundOrderId: "inbound", OutboundOrderId: "outbound", ProcessJobId: "process",
            ControlJobId: "control", InboundOrderVersion: 3);
        var proof = new VisitCompletion(visit.Id, device, definition.Carrier, EtchFirst.RecipeId, "process",
            "control", "outbound", "execution", 10, 9, home, definition.Wafers, ["run-1", "run-2"]);
        switch (variant)
        {
            case "foreign-visit":
                proof = proof with { VisitId = MesModule.VisitIdentity(definition, 0, 2) };
                break;
            case "stale-lot-cursor":
                lot = lot with { CurrentVisitId = MesModule.VisitIdentity(definition, 1, 1) };
                break;
            case "foreign-control-job":
                proof = proof with { ControlJobId = "other-job" };
                break;
            case "stale-control-job-version":
                proof = proof with { ControlJobVersion = 0 };
                break;
            case "foreign-outbound-order":
                proof = proof with { OutboundOrderId = "other-order" };
                break;
            case "unloaded-to-wrong-slot":
                proof = proof with { DeliverySlot = new(CarrierLocationKind.LoadPort, "port", 1) };
                break;
            case "partially-processed":
                proof = proof with { ProcessedWafers = [definition.Wafers[0]] };
                break;
            case "foreign-wafer":
                proof = proof with { ProcessedWafers = [definition.Wafers[0], new WaferId("foreign-wafer")] };
                break;
            case "duplicate-processing-run":
                proof = proof with { ProcessingRuns = ["run-1", "run-1"] };
                break;
            case "processing-only":
                visit = visit with { Status = VisitState.Processing };
                break;
        }

        Assert.Equal(accepted, MesModule.CompletionError(lot, visit, EtchFirst, proof) is null);
    }
}
