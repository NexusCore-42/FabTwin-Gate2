using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Material;
using Xunit;
using JournalFact = FabTwin.Contracts.Fact;

namespace FabTwin.Tests.Cim;

public sealed class FifoDispatchTests
{
    private static readonly ProductionTool First = new("ETCH", new("etch-a"), new("port-a"));
    private static readonly ProductionTool Second = new("ETCH", new("etch-z"), new("port-z"));
    private static readonly OperationDefinition Operation = new("op-etch", "ETCH", "etch-recipe");

    [Fact]
    public void SameTimeFifoWinsByLotIdAndToolIdDespiteReversedInputs()
    {
        var test = new MesLifecycleTests.Fixture(true, new ResourceProbe(), [Second, First], Operation);
        test.Submit("admit-b", MesCommands.Admit, MesLifecycleTests.SecondLot(), 1);
        test.Submit("admit-a", MesCommands.Admit, MesLifecycleTests.ValidLot(), 1);
        test.Engine.RunUntil(new(20));

        Assert.Collection(test.State.Decisions,
            first => AssertSelection(first, "lot-a", First),
            second => AssertSelection(second, "lot-b", Second));
        Assert.Contains(test.State.Decisions[1].Candidates,
            candidate => candidate.Equipment == First.Equipment && candidate.Rejection == "equipment-claimed");
        Assert.All(test.State.Visits, visit => Assert.Equal(VisitState.Claimed, visit.Status));
        Assert.All(test.State.Decisions, decision =>
        {
            Assert.Equal("fifo-v1", decision.PolicyVersion);
            Assert.Equal(new SimTime(6), decision.At);
            Assert.Contains("ReadySince", decision.TieBreak, StringComparison.Ordinal);
            Assert.Contains("EquipmentId", decision.TieBreak, StringComparison.Ordinal);
        });
        test.AssertReplay();
    }

    [Theory]
    [InlineData("recipe-unqualified")]
    [InlineData("equipment-fault")]
    public void IneligibleFirstLotDoesNotBlockLaterQualifiedLot(string firstRejection)
    {
        var test = new MesLifecycleTests.Fixture(true, new ResourceProbe(firstRejection), [First], Operation);
        test.Submit("admit-a", MesCommands.Admit, MesLifecycleTests.ValidLot(), 1);
        test.Submit("admit-b", MesCommands.Admit, MesLifecycleTests.SecondLot() with { ReleaseTime = new(9) }, 2);
        test.Engine.RunUntil(new(20));

        var chosen = Assert.Single(test.State.Decisions);
        AssertSelection(chosen, "lot-b", First);
        Assert.Contains(chosen.Candidates, candidate => candidate.LotId == "lot-a" &&
            candidate.Rejection == firstRejection);
        Assert.Equal(VisitState.Ready, test.State.Visits.Single(visit => visit.LotId == "lot-a").Status);
        Assert.Equal(VisitState.Claimed, test.State.Visits.Single(visit => visit.LotId == "lot-b").Status);
        test.AssertReplay();
    }

    [Fact]
    public void ReadyHeldLotIsSkippedAfterEquipmentAvailabilityIsRestored()
    {
        var test = new MesLifecycleTests.Fixture(true, new ResourceProbe(initialBlocked: true), [First], Operation);
        test.Submit("admit-a", MesCommands.Admit, MesLifecycleTests.ValidLot(), 1);
        test.Submit("admit-b", MesCommands.Admit, MesLifecycleTests.SecondLot() with { ReleaseTime = new(7) }, 2);
        test.Engine.RunUntil(new(6));
        Assert.Equal("equipment-unavailable", Assert.Single(test.State.Waits).Rejection);

        test.Submit("hold-a", MesCommands.Hold, new LotAction("lot-a", Reason: "Engineering review"), 7, EventPhase.Availability);
        test.Submit("equipment-ready", MesLifecycleTests.Fixture.ResourceChangeCommand, false, 7, EventPhase.Availability);
        test.Engine.RunUntil(new(20));

        var selection = Assert.Single(test.State.Decisions);
        AssertSelection(selection, "lot-b", First);
        Assert.Contains(selection.Candidates, candidate => candidate.LotId == "lot-a" && candidate.Rejection == "lot-held");
        Assert.Equal(LotState.Held, test.State.Lots.Single(lot => lot.Definition.Id == "lot-a").Status);
        test.AssertReplay();
    }

    [Fact]
    public void UnchangedConstraintsDoNotRepeatWaitsAndACommittedAvailabilityChangeWakesDispatch()
    {
        var test = new MesLifecycleTests.Fixture(true, new ResourceProbe(initialBlocked: true), [First], Operation);
        test.Submit("admit", MesCommands.Admit, MesLifecycleTests.ValidLot(), 1);
        test.Submit("still-blocked", MesLifecycleTests.Fixture.ResourceChangeCommand, true, 8, EventPhase.Availability);
        test.Engine.RunUntil(new(8));
        Assert.Empty(test.State.Decisions);
        Assert.Single(test.Records.SelectMany(record => record.Facts), fact => fact.Type == MesModule.DispatchWaitingFact);
        Assert.Empty(test.Engine.GetCheckpoint().Pending);

        test.Submit("equipment-ready", MesLifecycleTests.Fixture.ResourceChangeCommand, false, 9, EventPhase.Availability);
        test.Engine.RunUntil(new(20));
        var decision = Assert.Single(test.State.Decisions);
        AssertSelection(decision, "lot-a", First);
        Assert.Equal(new SimTime(9), decision.At);
        test.AssertReplay();
    }

    [Fact]
    public void CommitRevalidatesAnActuallyProposedTicketAgainstTheLatestAvailability()
    {
        var test = new MesLifecycleTests.Fixture(true, null, [First], Operation);
        test.Submit("admit", MesCommands.Admit, MesLifecycleTests.ValidLot(), 1);
        test.Engine.RunUntil(new(6));
        Assert.Equal(VisitState.Ready, Assert.Single(test.State.Visits).Status);
        var checkpoint = test.Engine.GetCheckpoint();
        var prior = new CheckpointView(checkpoint.Now, checkpoint.StateVersion, checkpoint.State);
        var mes = new MesModule(new MaterialModule(), new ResourceProbe());
        var proposal = Assert.IsType<CommandEnvelope>(mes.Propose(prior)) with { CausationId = "event:test-dispatch" };

        var valid = new RecordedDraft();
        mes.Plan(proposal, prior, valid);
        Assert.Contains(valid.Facts, fact => fact.Type == MesModule.DispatchDecisionFact);
        var stale = new RecordedDraft();
        mes.Plan(proposal, prior with
        {
            State = prior.State.Set(ResourceProbe.StateKey, JsonSerializer.SerializeToElement(true)),
            StateVersion = checked(prior.StateVersion + 1)
        }, stale);
        Assert.Empty(stale.Facts);
    }

    private static void AssertSelection(DispatchDecision decision, string lot, ProductionTool tool)
    {
        Assert.NotNull(decision.Selected);
        Assert.Equal(lot, decision.Selected!.LotId);
        Assert.Equal(tool.Equipment, decision.Selected.Equipment);
        Assert.Equal(tool.Port, decision.Selected.Port);
        Assert.Null(decision.Selected.Rejection);
    }

    private sealed class ResourceProbe(string? firstRejection = null, bool initialBlocked = false)
        : IDispatchResources, ICommandHandler, IStateReducer
    {
        internal const string StateKey = "test/tool-blocked";

        public string? Rejection(IReadView view, ProductionTool tool, string recipe, CarrierLocation source) =>
            (view.Get(StateKey)?.GetBoolean() ?? initialBlocked) ? "equipment-unavailable"
                : source.Slot == 1 ? firstRejection : null;

        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft) =>
            draft.Publish(new FactDraft("TestDispatchResourceChanged", 1, StateKey, "test-resources", command.Payload));

        public SimulationState Apply(JournalFact fact, SimulationState state) =>
            fact.Module == "test-resources" ? state.Set(StateKey, fact.Payload) : state;
    }

    private sealed record CheckpointView(SimTime Now, long StateVersion, SimulationState State) : IReadView
    {
        public JsonElement? Get(string key) => State.Get(key);
    }

    private sealed class RecordedDraft : ITransitionDraft
    {
        public List<FactDraft> Facts { get; } = [];
        public void Publish(FactDraft fact) => Facts.Add(fact);
        public void Schedule(CommandEnvelope command) => throw Unexpected();
        public void ScheduleAt(CommandEnvelope command, SimTime due) => throw Unexpected();
        public void ScheduleAfter(CommandEnvelope command, SimDuration delay) => throw Unexpected();
        public void Cancel(string commandId) => throw Unexpected();
        public ulong NextRandom(string stream) => throw Unexpected();
        public void Reject(string reason) => throw new InvalidOperationException(reason);

        private static InvalidOperationException Unexpected() =>
            new("An RTD claim should only stage deterministic lifecycle facts at this stage.");
    }
}
