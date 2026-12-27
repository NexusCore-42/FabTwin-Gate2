using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using Xunit;

namespace FabTwin.Tests.Integration;

public class ReviewRegressionTests
{
    static Gate3bScenarioConfiguration Load(string name) => Gate3bScenarioConfiguration.Load(
        Path.Combine(IntegrationFixture.RepositoryRoot,"scenarios","acceptance",name+".yaml"));
    static MesState Mes(IProductionSession s) =>
        CanonicalJson.Deserialize<MesState>(s.QueryState().State.Get(MesModule.StateKey)!.Value);

    static CommitRecord Act(IProductionSession s,Gate3bScenarioConfiguration c,string action,string lot)
    {
        var input=LiveOperations.Build(c,s.QueryState(),"review/"+action,action,
            JsonSerializer.SerializeToElement(new {lotId=lot,version=Mes(s).Lots.Single(l=>l.Definition.Id==lot).Version}),
            "reviewer","Inspection");
        s.Submit(input);
        CommitRecord? record;
        do {record=s.RunNext();Assert.NotNull(record);} while(record.Trigger?.Command.CommandId!=input.CommandId);
        return record;
    }

    [Fact]
    public void ARejectedDomainCommandCannotBecomeSuccessfulOnRetry()
    {
        using var f=new IntegrationFixture();
        using var live=new FabTwin.Server.LiveSession(f.At("studio"),"single",Load("gate3b_single_lot"));
        long Revision()=>JsonSerializer.SerializeToElement(live.Summary()).GetProperty("revision").GetInt64();
        var cmd=new FabTwin.Server.Intent("rejected",live.Id,Revision(),
            JsonSerializer.SerializeToElement(new {lotId="unknown",version=1}));
        void Send(FabTwin.Server.Intent input)=>live.Apply("hold-lot",input,(_,_)=>throw new NotSupportedException());
        var first=Assert.Throws<InvalidOperationException>(()=>Send(cmd));
        var after=Revision();
        Assert.True(after>cmd.ExpectedVersion);
        Assert.Equal(first.Message,Assert.Throws<InvalidOperationException>(()=>Send(cmd)).Message);
        Assert.Contains("conflict",Assert.Throws<InvalidOperationException>(()=>Send(cmd with {ExpectedVersion=after})).Message);
        Assert.Equal(after,Revision());
    }

    [Fact]
    public void BadVehicleAndMalformedRequestFailBeforeExecution()
    {
        var raw=File.ReadAllText(Path.Combine(IntegrationFixture.RepositoryRoot,"configs","scenarios","gate2_happy_path.yaml"));
        Gate2ScenarioConfiguration.Parse(raw);
        Assert.Throws<ScenarioConfigurationException>(()=>Gate2ScenarioConfiguration.Parse(
            raw.Replace("owner: oht-a","owner: unknown")));
        var bad=System.Text.RegularExpressions.Regex.Replace(raw,@"payload: \{""requestId""[^\r\n]+","payload: {}");
        Assert.Contains("payload",Assert.Throws<ScenarioConfigurationException>(()=>Gate2ScenarioConfiguration.Parse(bad)).Message);
    }

    [Theory]
    [InlineData("Pressure")]
    [InlineData("Dropout")]
    public void LastWaferNeedsReleaseBeforeLotCompletion(string kind)
    {
        using var f=new IntegrationFixture();
        var c=Load("gate5b_fdc_fault_lab");
        using var s=ProductionSessions.Create(c,f.At("quality.jsonl"));
        s.RunThroughTime(new(228));
        var command=LiveOperations.Build(c,s.QueryState(),"inject","process-inject",
            JsonSerializer.SerializeToElement(new {kind}),"reviewer","Quality");
        s.Submit(command);
        s.RunThroughTime(new(280));
        var lot=Mes(s).Lots.Single();
        Assert.Equal(LotState.Held,lot.Status);
        Assert.StartsWith("FDC/",lot.Reason);
        Assert.Equal(6,s.QueryState().State.Values.Count(k=>k.Key.StartsWith("etch/run/")));
        Assert.NotEqual(CommitOutcome.Rejected,Act(s,c,"release-hold",lot.Definition.Id).Outcome);
        s.Resume();
        Assert.Equal(LotState.Completed,Mes(s).Lots.Single().Status);
        Assert.Equal(6,s.QueryState().State.Values.Count(k=>k.Key.StartsWith("etch/run/")));
    }

    [Fact]
    public void FinalVisitWaitsForExplicitLotRelease()
    {
        using var f=new IntegrationFixture();
        var c=Load("gate3b_single_lot");
        using var s=ProductionSessions.Create(c,f.At("hold.jsonl"));
        s.RunThroughTime(new(35));
        var id=Mes(s).Lots.Single().Definition.Id;
        Assert.NotEqual(CommitOutcome.Rejected,Act(s,c,"hold-lot",id).Outcome);
        s.RunThroughTime(new(150));
        Assert.Equal(VisitState.Completed,Mes(s).Visits.Single().Status);
        var held=Mes(s).Lots.Single();
        Assert.Equal(LotState.Held,held.Status);
        Assert.Equal("Inspection",held.Reason);
        Assert.Null(held.FinishedAt);
        Assert.NotEqual(CommitOutcome.Rejected,Act(s,c,"release-hold",id).Outcome);
        s.Resume();
        Assert.Equal(LotState.Completed,Mes(s).Lots.Single().Status);
        Assert.Single(Mes(s).Visits);
    }

    [Fact]
    public void ManualHoldCannotMaskQueueExpiry()
    {
        using var f=new IntegrationFixture();
        var c=Load("gate4a_scheduling_lab");
        var plan=c.Mes.Scheduling!;
        c=c with { Mes=c.Mes with { Scheduling=plan with { Limits=[plan.Limits.Single() with {Action="Hold",MaxUs=20}] } } };
        using var s=ProductionSessions.Create(c,f.At("cqt.jsonl"));
        while(!MesReady())Assert.NotNull(s.RunNext());
        bool MesReady()=>s.QueryState().State.Get(MesModule.StateKey)!=null &&
            Mes(s).Visits.Any(v=>v.Index==1 && v.LotId=="lot-b" && v.Status==VisitState.Ready);
        Assert.NotEqual(CommitOutcome.Rejected,Act(s,c,"hold-lot","lot-b").Outcome);
        s.RunThroughTime(new(310));
        Assert.Equal("CQT_EXPIRED",Mes(s).Lots.Single(l=>l.Definition.Id=="lot-b").Reason);
        Assert.Equal(CommitOutcome.Rejected,Act(s,c,"release-hold","lot-b").Outcome);
    }
}
