using FabTwin.Material;
using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using Xunit;

namespace FabTwin.Tests.Integration;

public class RecipeTests
{
    static string Input => File.ReadAllText(Path.Combine(IntegrationFixture.RepositoryRoot,
        "scenarios","acceptance","gate4b_recipe.yaml"));
    static T Read<T>(IProductionSession session,string key) =>
        CanonicalJson.Deserialize<T>(session.QueryState().State.Get(key)!.Value);

    static void Withdraw(IProductionSession s,Gate3bScenarioConfiguration c)
    {
        var release=c.Rms!.Releases.Single(r=>r.Body.Revision==c.Rms.SelectedRevision);
        var data=JsonSerializer.SerializeToElement(new { recipeId=release.Body.Id,revision=release.Body.Revision,digest=release.Digest });
        s.Submit(LiveOperations.Build(c,s.QueryState(),"live/withdraw","withdraw-recipe",data,"qa","Containment"));
    }

    [Fact]
    public void TamperedBodyFailsAtImport()
    {
        Assert.Throws<ScenarioConfigurationException>(()=>Gate3bScenarioConfiguration.Parse(
            Input.Replace("\"durationUs\":35","\"durationUs\":36")));
    }

    [Theory]
    [InlineData("approval","RMS_NOT_APPROVED")]
    [InlineData("missing","RMS_VERSION_MISSING")]
    [InlineData("tool","RMS_TOOL_MISMATCH")]
    [InlineData("product","RMS_OPERATION_MISMATCH")]
    [InlineData("step","RMS_OPERATION_MISMATCH")]
    [InlineData("chamber","RMS_CHAMBER_MISMATCH")]
    [InlineData("duration","RMS_PARAMETER_RANGE")]
    [InlineData("before","RMS_WITHDRAWN")]
    [InlineData("before-start","RMS_WITHDRAWN")]
    public void DenialHoldsProduction(string field,string code)
    {
        using var f=new IntegrationFixture();
        var c=Gate3bScenarioConfiguration.Parse(Input);
        var first=c.Rms!.Releases.First().Body;
        var body=field switch
        {
            "tool"=>first with { Equipment="other" },
            "product"=>first with { Product="other" },
            "step"=>first with { Operation="other" },
            "chamber"=>first with { Chamber="other" },
            "duration"=>first with { DurationUs=51 },
            _=>first
        };
        c=c with { Rms=new([new(body,CanonicalJson.Hash(body),field!="approval")],field=="missing"?9:1) };
        using(var s=ProductionSessions.Create(c,f.At("deny.jsonl")))
        {
            if (field.StartsWith("before",StringComparison.Ordinal))
            {
                s.RunThroughTime(new(field=="before"?5:29));
                if (field=="before-start")
                    Assert.Null(Assert.Single(Read<EquipmentJobs>(s,"device-jobs/etch-a").ProcessJobs).Snapshot);
                Withdraw(s,c);
            }
            s.Resume();
            Assert.Equal(code,Assert.Single(Read<RecipeState>(s,RecipeState.Key).Denials).Code);
            var mes=Read<MesState>(s,MesModule.StateKey);
            Assert.Equal(LotState.Held,Assert.Single(mes.Lots).Status);
            Assert.Equal(VisitState.Held,Assert.Single(mes.Visits).Status);
        }
        Assert.DoesNotContain("ProcessingStarted",File.ReadAllText(f.At("deny.jsonl")));
    }

    [Theory]
    [InlineData(1,10)]
    [InlineData(2,35)]
    public void FrozenDurationSurvivesWithdrawalAndRestore(int version,long duration)
    {
        using var f=new IntegrationFixture();
        var c=Gate3bScenarioConfiguration.Parse(Input.Replace("revision: 1\n    pickup","revision: "+version+"\n    pickup")
            .Replace("revision: 1\r\n    pickup","revision: "+version+"\r\n    pickup"));
        var path=f.At("source.jsonl");
        var copy=f.At("copy.jsonl");
        var checkpoint=f.At("bound.json");
        using(var s=ProductionSessions.Create(c,path))
        {
            s.RunThroughTime(new(41));
            var work=Assert.Single(Read<EquipmentState>(s,"equipment/etch-a").Chambers).Work;
            Assert.Equal(ChamberWorkKind.Process,work!.Kind);
            Assert.Equal(duration,work.Remaining.Microseconds);
            Withdraw(s,c);
            s.RunThroughTime(new(42));
            Assert.Single(Read<RecipeState>(s,RecipeState.Key).Withdrawals);
            s.Save(checkpoint);
            File.Copy(path,copy);
            s.Resume();
            var pj=Assert.Single(Read<EquipmentJobs>(s,"device-jobs/etch-a").ProcessJobs);
            Assert.Equal(2,pj.Processed.Distinct().Count());
            Assert.Equal(version,pj.Snapshot!.Body.Revision);
            Assert.Equal(pj.RequestedDigest,pj.Snapshot.Digest);
            Assert.Equal(LotState.Completed,Assert.Single(Read<MesState>(s,MesModule.StateKey).Lots).Status);
        }
        using(var fork=ProductionSessions.RestoreInteractive(c,copy,checkpoint)) fork.Resume();
        Assert.Equal(File.ReadAllBytes(path),File.ReadAllBytes(copy));
    }

    [Theory]
    [InlineData(1,false,false)]
    [InlineData(2,false,false)]
    [InlineData(1,true,false)]
    [InlineData(2,true,false)]
    [InlineData(2,true,true)]
    public void ClusterRmsFault(int version,bool withdraw,bool excess)
    {
        using var f=new IntegrationFixture();
        var lines=Input.Split((char)10); var cluster=File.ReadAllLines(Path.Combine(IntegrationFixture.RepositoryRoot,"scenarios","acceptance","gate3d2_cluster.yaml")); foreach(var field in new[]{"    robots:", "    modules:"})lines[Array.FindIndex(lines,l=>l.StartsWith(field))]=cluster.First(l=>l.StartsWith(field)); var source=Gate3bScenarioConfiguration.Parse(string.Join((char)10,lines));
        var c=source with {Rms=source.Rms! with {SelectedRevision=version}};
        using var s=ProductionSessions.Create(c,f.At("test.jsonl"));
        void Act(string action){
            var state=s.QueryState();
            var tool=Read<EquipmentState>(s,"equipment/etch-a");
            var fault=tool.FaultHistory?.LastOrDefault();
            var data=JsonSerializer.SerializeToElement(new {equipmentId="etch-a",faultId=fault?.Id,version=fault?.Version,confirmed=true});
            var command=LiveOperations.Build(c,state,"live/"+action,action,data,"operator","Recipe fault");
            s.Submit(command);
            CommitRecord? result;
            do { result=s.RunNext(); Assert.NotNull(result); } while(result.Trigger?.Command.CommandId!=command.CommandId);
            Assert.True(result.Outcome!=CommitOutcome.Rejected,action+" "+result.Reason);
        }
        s.RunThroughTime(new(10)); while(Read<EquipmentState>(s,"equipment/etch-a").Chambers.Single().Work?.Kind!=ChamberWorkKind.Process)Assert.NotNull(s.RunNext());
        var started=s.QueryState().Now;
        s.RunThroughTime(started+new SimDuration(3));
        Act("equipment-fault");
        if(withdraw) Withdraw(s,c);
        s.RunThroughTime(s.QueryState().Now+new SimDuration(40));
        Act("ack-fault");
        var expected=version==1?10:35;
        if (excess)
        {
            var clock=s.QueryState();
            var tool=Read<EquipmentState>(s,"equipment/etch-a");
            var fault=tool.FaultHistory!.Value.Last();
            var invalid=new SimDuration(expected+1);
            var chamber=tool.Chambers.Single();
            tool=tool with {
                Chambers=[chamber with { Work=chamber.Work! with { Remaining=invalid } }],
                FaultHistory=[fault with { Pause=fault.Pause! with { Remaining=invalid } }]
            };
            var state=clock.State.Set("equipment/etch-a",CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(tool)));
            var data=JsonSerializer.SerializeToElement(new {equipmentId="etch-a",faultId=fault.Id,version=fault.Version,confirmed=true});
            var cmd=LiveOperations.Build(c,clock,"live/clear","clear-fault",data,"operator","Recovery");
            var draft=new ChamberRecoveryTests.RecoveryProposal();
            new EquipmentModule(new MaterialModule(), null, null, productionMode:true).Handlers[cmd.Type]
                .Plan(cmd,new ChamberRecoveryTests.EvidenceView(clock with {State=state},Read<MaterialState>(s,MaterialModule.StateKey)),draft);
            Assert.Contains("REMAINING_TIME_INVALID",draft.Rejection);
            Assert.Empty(draft.Facts);
            return;
        }
        Act("clear-fault");
        var resumed=Read<EquipmentState>(s,"equipment/etch-a").Chambers.Single().Work!;
        Assert.Equal(expected-3,resumed.Due.Microseconds-s.QueryState().Now.Microseconds);
        s.Resume();
        var pj=Assert.Single(Read<EquipmentJobs>(s,"device-jobs/etch-a").ProcessJobs);
        Assert.Equal(2,pj.ProcessingRuns!.Value.Length);
        Assert.Equal(2,pj.Processed.Distinct().Count());
        Assert.Equal(LotState.Completed,Assert.Single(Read<MesState>(s,MesModule.StateKey).Lots).Status);
    }
}

