using System.Text.Json;
using FabTwin.Equipment;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Material;
using Xunit;

namespace FabTwin.Tests.Integration;

public class SchedulingTests
{
    static Gate3bScenarioConfiguration Load(string name="scheduling_lab") =>
        Gate3bScenarioConfiguration.Load(Path.Combine(IntegrationFixture.RepositoryRoot,"scenarios","acceptance","gate4a_"+name+".yaml"));
    static MesState State(IProductionSession s) =>
        CanonicalJson.Deserialize<MesState>(s.QueryState().State.Get(MesModule.StateKey)!.Value);

    [Theory]
    [InlineData("FIFO","lot-a")]
    [InlineData("PRIORITY","lot-c")]
    [InlineData("SPT","lot-b")]
    [InlineData("EDD","lot-d")]
    [InlineData("FAB_BALANCED","lot-c")]
    public void PolicySelectsEligibleVisit(string policy,string first)
    {
        using var f=new IntegrationFixture();
        var c=Load();
        c=c with { Mes=c.Mes with { Scheduling=c.Mes.Scheduling! with { Policy=policy } } };
        using var s=ProductionSessions.Create(c,f.At("log.jsonl"));
        s.RunThroughTime(new(6));
        var mes=State(s);
        Assert.Equal(first,mes.Decisions.First().Selected!.LotId);
        Assert.Equal(2,mes.Decisions.Select(d=>d.Selected!.Equipment).Distinct().Count());
        Assert.Equal(2,mes.Decisions.Select(d=>d.Selected!.VisitId).Distinct().Count());
        Assert.Contains(mes.Decisions[1].Candidates,x=>x.Rejection=="equipment-claimed");
        Assert.All(mes.Decisions,d=>Assert.Equal(policy,d.PolicyVersion));
    }

    [Fact]
    public void PartialWaitIsAnAdmissionConstraintEvenForTheOnlyCarrier()
    {
        using var f=new IntegrationFixture();
        var source=Load("production_mix");
        var one=source.Lots.Single(x=>x.Wafers.Length==1);
        var c=source with { Lots=[one] };
        using var s=ProductionSessions.Create(c,f.At("log.jsonl"));
        s.RunThroughTime(new(one.ReleaseTime.Microseconds+54));
        Assert.Empty(State(s).Decisions);
        Assert.All(State(s).Waits,candidate=>Assert.Equal("batch-wait",candidate.Rejection));
        s.RunThroughTime(new(one.ReleaseTime.Microseconds+55));
        Assert.Equal(one.Id,Assert.Single(State(s).Decisions).Selected!.LotId);
    }

    [Fact]
    public void DeadlineIncludesDeliveryAndSetupAndAllowsExactStart()
    {
        using var f=new IntegrationFixture();
        var source=Load();
        var one=source with { Lots=[source.Lots.First()] };
        using var baseline=ProductionSessions.Create(one,f.At("base.jsonl"));
        baseline.Resume();
        var state=State(baseline);
        var second=state.Visits.Single(v=>v.Index==1);
        var started=state.Scheduling!.Intervals.First(i=>i.Visit==second.Id&&!i.Setup).Start;
        var elapsed=started-second.ReadySince.Microseconds;
        foreach(var delta in new[]{0,-1})
        {
            var cfg=one with { Mes=one.Mes with { Scheduling=one.Mes.Scheduling! with
                { Limits=[state.Scheduling.Limits.Single() with { MaxUs=elapsed+delta,Action="Hold" }] } } };
            using var run=ProductionSessions.Create(cfg,f.At($"hold{delta}.jsonl"));
            run.Resume();
            var current=State(run);
            Assert.Equal(delta==0?LotState.Completed:LotState.Held,current.Lots.Single().Status);
            Assert.Equal(delta==0?2:1,current.Scheduling!.Intervals.Count(i=>!i.Setup));
            Assert.Equal(2,current.Decisions.Length);
            var ledger=CanonicalJson.Deserialize<FabTwin.Contracts.Gate2.MaterialState>(run.QueryState().State.Get(MaterialModule.StateKey)!.Value);
            Assert.NotNull(ledger.FindCarrier(one.Lots.Single().Carrier));
            Assert.NotNull(ledger.FindWafer(one.Lots.Single().Wafers.Single()));
        }
    }

    [Fact]
    public void ExpiredHoldIsUniqueAndDoesNotStartWork()
    {
        using var f=new IntegrationFixture();
        var c=Load();
        var plan=c.Mes.Scheduling!;
        c=c with { Mes=c.Mes with { Scheduling=plan with { Limits=[plan.Limits.Single() with { Action="Hold", MaxUs=10 }] } } };
        using var s=ProductionSessions.Create(c,f.At("log.jsonl"));
        s.Resume();
        var m=State(s);
        Assert.Equal(6,m.Lots.Count(l=>l.Status==LotState.Held && l.Reason=="CQT_EXPIRED"));
        Assert.All(m.Scheduling!.Intervals.Where(i=>!i.Setup),i=>Assert.Equal(0,m.Visits.Single(v=>v.Id==i.Visit).Index));
        Assert.Equal(6,m.Scheduling.Intervals.Count(i=>!i.Setup));
    }

    [Fact]
    public void BatchUsesOneRealRunPerVisitWithExactMembers()
    {
        using var f=new IntegrationFixture();
        var c=Load("production_mix");
        using var s=ProductionSessions.Create(c,f.At("log.jsonl"));
        s.Resume();
        var m=State(s);
        var ledger=CanonicalJson.Deserialize<FabTwin.Contracts.Gate2.MaterialState>(s.QueryState().State.Get(MaterialModule.StateKey)!.Value);
        Assert.Equal(18,m.Visits.Length);
        Assert.All(m.Lots,l=>Assert.Equal(LotState.Completed,l.Status));
        foreach(var v in m.Visits)
        {
            var l=m.Lots.Single(x=>x.Definition.Id==v.LotId);
            var run=Assert.Single(m.Scheduling!.Intervals.Where(i=>i.Visit==v.Id&&!i.Setup));
            Assert.Equal(l.Definition.Wafers.Select(w=>w.Value).Order(),run.Wafers.Order());
            Assert.Equal(run.Id,Assert.Single(v.Completion!.ProcessingRuns));
            Assert.True(run.End>run.Start);
            if(run.Wafers.Length==1) Assert.True(v.StartedAt!.Value.Microseconds-v.ReadySince.Microseconds>=55);
            Assert.All(l.Manifest!.Assignments,a=>Assert.Equal(a.Slot,ledger.FindWafer(a.Wafer)!.Location.Slot));
        }
    }

    [Fact]
    public void InterruptedBatchKeepsItsMembersAndExcludesPauseFromProcessing()
    {
        using var f=new IntegrationFixture();
        var c=Load("production_mix");
        using var s=ProductionSessions.Create(c,f.At("log.jsonl"));
        s.RunThroughTime(new(0));
        for (var i=0;i<800 && !State(s).Scheduling!.Intervals.Any(x=>!x.Setup && x.Wafers.Length>1);i++)
            Assert.NotNull(s.RunNext());
        var work=State(s).Scheduling!.Intervals.First(x=>!x.Setup && x.Wafers.Length>1);
        void Act(string action)
        {
            var state=s.QueryState();
            var tool=CanonicalJson.Deserialize<EquipmentState>(state.State.Get("equipment/"+work.Tool)!.Value);
            var fault=tool.FaultHistory?.LastOrDefault();
            var data=JsonSerializer.SerializeToElement(new {equipmentId=work.Tool,faultId=fault?.Id,version=fault?.Version,confirmed=true});
            var command=LiveOperations.Build(c,state,"batch/"+action,action,data,"operator","Batch inspection");
            s.Submit(command);
            CommitRecord? result;
            do { result=s.RunNext(); Assert.NotNull(result); } while(result.Trigger?.Command.CommandId!=command.CommandId);
            Assert.NotEqual(CommitOutcome.Rejected,result.Outcome);
        }
        Act("equipment-fault");
        s.RunThroughTime(new(work.Start+14));
        Act("ack-fault");
        Act("clear-fault");
        s.Resume();
        var final=State(s);
        var interval=final.Scheduling!.Intervals.Single(i=>i.Id==work.Id);
        Assert.Equal(14,interval.PausedUs);
        var spec=final.Scheduling.Capabilities.Single(x=>x.Tool==work.Tool && x.Recipe==work.Recipe);
        Assert.Equal(spec.ProcessUs,interval.End-work.Start-interval.PausedUs);
        Assert.All(final.Lots,l=>Assert.Equal(LotState.Completed,l.Status));
    }

    [Fact]
    public void QueueCheckpointAndRecipeIntervalsAreDeterministic()
    {
        using var f=new IntegrationFixture();
        var c=Load();
        var path=f.At("a.jsonl");
        var copy=f.At("b.jsonl");
        var snapshot=f.At("pause.json");
        using(var s=ProductionSessions.Create(c,path))
        {
            s.RunThroughTime(new(230));
            Assert.Contains(State(s).Visits,v=>v.Index==1);
            s.Save(snapshot);
            File.Copy(path,copy);
            s.Resume();
            var m=State(s);
            Assert.Equal(12,m.Decisions.Select(d=>d.Selected!.VisitId).Distinct().Count());
            foreach(var g in m.Scheduling!.Intervals.GroupBy(i=>i.Tool))
            {
                string? current=null;
                long end=0;
                foreach(var i in g)
                {
                    Assert.True(i.Start>=end);
                    if(i.Setup)
                    {
                        Assert.NotEqual(current,i.Recipe);
                        Assert.Equal(24,i.End-i.Start);
                        current=i.Recipe;
                    }
                    else Assert.Equal(current,i.Recipe);
                    end=i.End!.Value;
                }
            }
        }
        using(var fork=ProductionSessions.RestoreInteractive(c,copy,snapshot)) fork.Resume();
        Assert.Equal(File.ReadAllBytes(path),File.ReadAllBytes(copy));
    }
}
