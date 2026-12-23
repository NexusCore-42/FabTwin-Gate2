using System.Reflection;
using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Persistence;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class ReliabilityTests
{
    private static Gate3bScenarioConfiguration Interior => Gate3bScenarioConfiguration.Load(
        Path.Combine(IntegrationFixture.RepositoryRoot, "scenarios", "acceptance", "gate3d_internal_transfer.yaml"));

    [Fact]
    public void ActiveStageNeedsItsOwnValidTimerAndFailedSiblingDoesNotEraseProgress()
    {
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(Interior, fixture.At("timer.jsonl"));
        session.RunThroughTime(new(85));
        var clock = session.QueryState();
        var stage = clock.Pending.First(p => p.Command.Type == "equipment.advance-job" && p.Command.Target=="etch-a");
        var valid = clock with { Pending = [stage] };
        Assert.Equal(1, ProductionStateClassifier.Evaluate(valid).ProgressCapable);
        Assert.Equal("Stalled", ProductionStateClassifier.Evaluate(clock with { Pending=[] }).State);
        foreach (var invalid in new[] { stage.Command with { Type="audit.report" },
            stage.Command with { Due = new(500) }, stage.Command with { Target = "etch-b" } })
        {
            var stalled = clock with { Pending = [stage with { Command=invalid }] };
            Assert.Equal(0, ProductionStateClassifier.Evaluate(stalled).ProgressCapable);
        }
        var mes = CanonicalJson.Deserialize<MesState>(clock.State.Get(MesModule.StateKey)!.Value);
        var current = mes.Lots.First(l=>l.Status==LotState.InProduction);
        foreach (var status in new[]{ LotState.Created, LotState.Failed, LotState.Held })
        {
            var other = current with { Definition=current.Definition with { Id="sibling" }, Status=status, CurrentVisitId=null };
            var copy = mes with { Lots=[current,other] };
            var state = clock.State.Set(MesModule.StateKey, JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(copy)));
            var summary = ProductionStateClassifier.Evaluate(valid with { State=state });
            Assert.Equal(1, summary.ProgressCapable);
            Assert.Equal(status==LotState.Created?"ProductionRunning":"PartiallyRunning",summary.State);
        }
    }

    [Fact]
    public void HistoryRejectsDamagedCacheAndJournalAndRebuildsFromVerifiedSource()
    {
        using var fixture = new IntegrationFixture();
        var original = fixture.At("source.jsonl");
        using (var session = ProductionSessions.Create(Interior, original))
            session.RunThroughTime(new(140));
        var path = fixture.At("private-copy.jsonl");
        File.Copy(original,path);
        var doc = JsonlJournal.Read(path);
        var n = (long)doc.Entries.Count;
        Assert.True(n>128);
        // Reflection is limited to the test. Storage remains inaccessible to production clients.
        var type = typeof(FabTwin.Server.Intent).Assembly.GetType("FabTwin.Server.HistoryIndex",true)!;
        using var index = (IDisposable)Activator.CreateInstance(type,true)!;
        object Query(long target) => type.GetMethod("Query")!.Invoke(index,[path,doc.Manifest.ScenarioHash,n,target])!;
        var expected = CanonicalJson.Hash(((System.Runtime.CompilerServices.ITuple)Query(128))[0]);
        var cache = (FileStream)type.GetField("store",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(index)!;
        cache.SetLength(0);
        Assert.IsAssignableFrom<IOException>(Assert.Throws<TargetInvocationException>(()=>Query(128)).InnerException);
        Assert.Equal(expected,CanonicalJson.Hash(((System.Runtime.CompilerServices.ITuple)Query(128))[0]));
        using (var copy = File.OpenWrite(path)) copy.WriteByte(0);
        Assert.IsType<InvalidDataException>(Assert.Throws<TargetInvocationException>(()=>Query(128)).InnerException);
        File.Copy(original,path,true);
        Assert.Equal(expected,CanonicalJson.Hash(((System.Runtime.CompilerServices.ITuple)Query(128))[0]));
        using (var copy = File.OpenWrite(path)) copy.SetLength(10);
        Assert.IsAssignableFrom<IOException>(Assert.Throws<TargetInvocationException>(()=>Query(128)).InnerException);
    }
}
