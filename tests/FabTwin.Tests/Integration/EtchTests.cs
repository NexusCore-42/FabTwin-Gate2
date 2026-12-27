using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Equipment;
using FabTwin.ProcessControl;
using Xunit;

namespace FabTwin.Tests.Integration;

public class EtchTests
{
    static Gate3bScenarioConfiguration Config(string mode="Auto",bool fault=true)
    {
        var cfg=Gate3bScenarioConfiguration.Load(Path.Combine(IntegrationFixture.RepositoryRoot,"scenarios","acceptance",
            fault?"gate5b_fdc_fault_lab.yaml":"gate5b_process_control_lab.yaml"));
        return cfg with {ProcessControl=cfg.ProcessControl! with {Mode=mode}};
    }
    static EtchRun[] Runs(IProductionSession s)=>s.QueryState().State.Values
        .Where(k=>k.Key.StartsWith("etch/run/",StringComparison.Ordinal))
        .Select(k=>CanonicalJson.Deserialize<EtchRun>(k.Value)).OrderBy(r=>r.Number).ToArray();
    static EtchState State(IProductionSession s)=>EtchState.From(s.QueryState().State.Get(EtchState.Key))!;
    static ProductionLot Lot(IProductionSession s)=>CanonicalJson.Deserialize<MesState>(s.QueryState().State.Get(MesModule.StateKey)!.Value).Lots.Single();
    static void Send(IProductionSession s,Gate3bScenarioConfiguration cfg,string action,object args)
    {
        var cmd=LiveOperations.Build(cfg,s.QueryState(),"live/"+action,action,JsonSerializer.SerializeToElement(args),"engineer","Verified");
        s.Submit(cmd);
        CommitRecord? record;
        do{record=s.RunNext();Assert.NotNull(record);}while(record.Trigger?.Command.CommandId!=cmd.CommandId);
        Assert.True(record.Outcome!=CommitOutcome.Rejected,record.Reason);
    }

    [Theory]
    [InlineData("Pressure","PressureHigh")]
    [InlineData("Spike","RFPowerSpike")]
    [InlineData("Dropout","SensorMissing")]
    public void AlarmBlocksOnlyAfterReturn(string kind,string code)
    {
        using var f=new IntegrationFixture();
        var cfg=Config();
        using var s=ProductionSessions.Create(cfg,f.At("fdc.jsonl"));
        s.RunThroughTime(new(72));
        Assert.Empty(Assert.Single(Runs(s)).Detections);
        Send(s,cfg,"process-inject",new {kind});
        s.RunThroughTime(new(120));
        var runs=Runs(s);
        Assert.Equal(2,runs.Length);
        var r=runs.Last();
        Assert.Equal(code,Assert.Single(r.Detections).Code);
        Assert.Equal(kind=="Dropout",r.Result!.Measured==null);
        Assert.Equal(r.Input,r.Result.Decision.Next);
        Assert.Equal(LotState.Held,Lot(s).Status);
        Assert.NotNull(State(s).Blocked);
        Assert.Contains(r.RunId,Lot(s).Reason);
        Send(s,cfg,"release-hold",new {lotId=Lot(s).Definition.Id,version=Lot(s).Version});
        s.Resume();
        Assert.Equal(LotState.Completed,Lot(s).Status);
        Assert.Equal(6,Runs(s).Length);
        Assert.Equal(6,Runs(s).Select(a=>a.Wafer).Distinct().Count());
    }

    [Theory]
    [InlineData(55)]
    [InlineData(72)]
    [InlineData(231)]
    public void RestorePreservesHistoryAndPendingInput(long time)
    {
        using var f=new IntegrationFixture();
        var c=Config("Auto",false);
        var a=f.At("online.jsonl");var b=f.At("copy.jsonl");var snap=f.At("check.json");
        using(var s=ProductionSessions.Create(c,a))
        {
            s.RunThroughTime(new(time));
            if(time==55){Assert.Null(Runs(s).Last().Actual);Assert.InRange(Runs(s).Last().Samples.Length,2,11);}
            else Assert.NotNull(State(s).Pending);
            s.Save(snap);File.Copy(a,b);
            s.Resume();
            var runs=Runs(s);
            Assert.Equal(25,runs.Length);
            Assert.Single(runs.Select(x=>x.Snapshot.Digest).Distinct());
            Assert.Equal(24,runs.Skip(1).Select(x=>x.Source).Distinct().Count());
            Assert.All(runs,r=>{
                Assert.Equal(12,r.Samples.Length);
                Assert.Equal(Enumerable.Range(0,12),r.Samples.Select(x=>x.Index));
                Assert.True(r.Result!.Time>r.Completed);
                Assert.Equal(35,r.Completed-r.Started);
                if(r.Number>1)Assert.Equal(runs[r.Number-2].Result!.Decision.Next,r.Input);
            });
        }
        using(var restored=ProductionSessions.RestoreInteractive(c,b,snap))restored.Resume();
        Assert.Equal(File.ReadAllBytes(a),File.ReadAllBytes(b));
    }

    [Fact]
    public void PausedTraceUsesOnlyProcessingTime()
    {
        using var f=new IntegrationFixture();
        var c=Config();
        using var s=ProductionSessions.Create(c,f.At("fault.jsonl"));
        s.RunThroughTime(new(45));
        Send(s,c,"equipment-fault",new {equipmentId="etch-a"});
        var paused=Assert.Single(Runs(s));
        s.RunThroughTime(new(85));
        Assert.Equal(CanonicalJson.Hash(paused),CanonicalJson.Hash(Assert.Single(Runs(s))));
        Assert.Null(paused.Result);
        foreach(string action in new[]{"ack-fault","clear-fault"})
        {
            var tool=CanonicalJson.Deserialize<EquipmentState>(s.QueryState().State.Get("equipment/etch-a")!.Value);
            var fault=tool.FaultHistory!.Value.Last();
            Send(s,c,action,new {equipmentId="etch-a",faultId=fault.Id,version=fault.Version,confirmed=true});
        }
        s.Resume();
        var done=Runs(s).First();
        Assert.Equal(75,done.Completed-done.Started);
        Assert.Equal(12,done.Samples.Select(x=>x.Index).Distinct().Count());
        Assert.DoesNotContain(done.Samples,x=>x.Time>45 && x.Time<85);
        Assert.Equal(LotState.Completed,Lot(s).Status);
    }

    [Fact]
    public void StatisticsAndSafety()
    {
        var p=Config().ProcessControl! with {Center=100,MrBar=1.128m};
        Assert.Null(Quality.Baseline([]));
        Assert.Null(Quality.Baseline([1]));
        Assert.Null(Quality.Baseline([1,1]));
        Assert.Equal((100m,2m),Quality.Baseline([98,100,102])!.Value);
        Assert.True(Quality.Evaluate(p,[],104).Ooc);
        Assert.False(Quality.Evaluate(p,[],104).Oos);
        Assert.True(Quality.Evaluate(p,[],106).Oos);
        Assert.Contains("MR",Quality.Evaluate(p,[100],104).Rules);
        Assert.Contains("Trend6",Quality.Evaluate(p,[97,98,99,100,101],102).Rules);
        Assert.Contains("Side8",Quality.Evaluate(p,[101,101,101,101,101,101,101],101).Rules);
        Assert.False(Quality.Evaluate(p,[],103).Ooc);
        Assert.Equal(98.8m,Quality.Decide(p,1,100,0,104,false).Next);
        Assert.Equal(101.2m,Quality.Decide(p,1,100,0,96,false).Next);
        Assert.Equal(100,Quality.Decide(p,1,100,0,null,false).Next);
        Assert.Equal(100,Quality.Decide(p,1,100,0,104,true).Next);
        Assert.Equal(86,Quality.Decide(p,1,86,20,110,false).Next);
        Assert.Equal(114,Quality.Decide(p,1,114,-20,90,false).Next);
        Assert.False((p with {Gain=0}).Valid);
        Assert.False((p with {Lambda=1.1m}).Valid);
        Assert.False((p with {Step=-1}).Valid);
        Assert.False((p with {Mode="Other"}).Valid);
        Assert.Equal(100,Quality.Decide(p with {Mode="Off"},1,100,0,104,false).Next);
        var advice=Quality.Decide(p with {Mode="MonitorOnly"},1,100,0,104,false);
        Assert.Equal(100,advice.Next);
        Assert.True(advice.Requested<100);
        var points=Enumerable.Range(0,12).Select(i=>new Sensor(i,i,65,56,100,80)).ToImmutableArray();
        Assert.Empty(Quality.Detect(p,points[..2],null));
        Assert.Single(Quality.Detect(p,points,null));
        Assert.Contains(Quality.Detect(p,points,52),d=>d.Code=="ProcessDrift");
    }

    [Fact]
    public void MismatchCannotReuseController()
    {
        var raw=File.ReadAllText(Path.Combine(IntegrationFixture.RepositoryRoot,"scenarios","acceptance","gate5b_process_control_lab.yaml"));
        foreach(var wrong in new[]{raw.Replace("\"revision\":2,\"mode\"","\"revision\":1,\"mode\""),
            raw.Replace("    equipment: etch-a\n    port: lp-a","    equipment: etch-b\n    port: lp-b").Replace("    equipment: etch-a\r\n    port: lp-a","    equipment: etch-b\r\n    port: lp-b"),
            raw.Replace("\"value\":\"ch-a\"","\"value\":\"other\"")})
            Assert.Throws<ScenarioConfigurationException>(()=>Gate3bScenarioConfiguration.Parse(wrong));
    }

    [Fact]
    public void SameDisturbancesAndFeedbackOnlyAfterMeasurement()
    {
        using var f=new IntegrationFixture();
        EtchRun[] Execute(string mode)
        {
            var c=Config(mode);
            c=c with {ProcessControl=c.ProcessControl! with { Drift=-0.6m }};
            using var s=ProductionSessions.Create(c,f.At(mode+".jsonl"));
            s.RunThroughTime(new(71));
            var first=Assert.Single(Runs(s));
            Assert.NotNull(first.Actual);
            Assert.Null(first.Result);
            Assert.Null(State(s).Pending);
            s.Resume();
            return Runs(s);
        }
        var off=Execute("Off");
        var monitor=Execute("MonitorOnly");
        var auto=Execute("Auto");
        Assert.Equal(off.Select(x=>x.Result!.Measured),monitor.Select(x=>x.Result!.Measured));
        Assert.True(auto.Last().Input>100);
        for(int i=0;i<off.Length;i++)
        {
            Assert.Equal(off[i].Drift,auto[i].Drift);
            Assert.Equal(off[i].Result!.Measured-off[i].Actual,auto[i].Result!.Measured-auto[i].Actual);
            Assert.Equal(off[i].Snapshot.Digest,auto[i].Snapshot.Digest);
        }
    }
}
