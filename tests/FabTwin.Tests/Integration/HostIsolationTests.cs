using System.Text;
using FabTwin.Cim.Mes;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using Xunit;

namespace FabTwin.Tests.Integration;

public sealed class HostIsolationTests
{
    private static readonly EquipmentId Tool = new("etch-a");
    private static readonly string Scenario = Path.Combine(IntegrationFixture.RepositoryRoot,
        "scenarios", "acceptance", "gate3br_minimal.yaml");

    [Fact]
    public void RunningBeforeHostConfirmationIsVisibleOnlyToAudit()
    {
        using var fixture = new IntegrationFixture();
        using var session = ProductionSessions.Create(Gate3bScenarioConfiguration.Load(Scenario), fixture.At("host.jsonl"));
        var observedLag = false;
        while (session.RunNext() is not null)
        {
            var audit = new AuditReadView(session.QueryState());
            if (audit.Get(EquipmentJobs.Key(Tool)) is not { } data ||
                CanonicalJson.Deserialize<EquipmentJobs>(data).Active is null)
                continue;
            var host = new HostReadView(audit);
            Assert.NotNull(EquipmentModule.Read(audit, Tool));
            Assert.Throws<UnauthorizedAccessException>(() => EquipmentModule.Read(host, Tool));
            Assert.Throws<UnauthorizedAccessException>(() => host.Get(EquipmentJobs.Key(Tool)));
            Assert.Throws<UnauthorizedAccessException>(() => host.Get(BehaviorState.Key(Tool)));
            Assert.Throws<UnauthorizedAccessException>(() => host.Get("future-private-state"));
            var observations = Assert.IsType<EapState>(EapModule.Read(host));
            if (!observations.Jobs.Any(job => job.Status == ControlJobStatus.Running))
            {
                observedLag = true;
                break;
            }
        }
        Assert.True(observedLag);
        var end = new HostReadView(new AuditReadView(session.Resume()));
        Assert.Equal(LotState.Completed, Assert.Single(MesModule.Read(end)!.Lots).Status);
        Assert.Single(MesModule.Read(end)!.Decisions);
    }

    [Fact]
    public void StaleHostEligibilityProducesPhysicalRefusalBeforeAlarmAndSingleClaimAfterRecovery()
    {
        using var fixture = new IntegrationFixture();
        var payload = Encoding.UTF8.GetString(CanonicalJson.Serialize(new SetFault(Tool, null, "interlock")));
        var commands = $"""
            commands:
              - id: trip
                atMicroseconds: 5
                phase: availability
                type: {EquipmentCommands.Fault}
                target: {Tool.Value}
                payload: {payload}
              - id: clear
                atMicroseconds: 10
                phase: availability
                type: {EquipmentCommands.Recover}
                target: {Tool.Value}
                payload: {payload}
            """;
        var path = fixture.Write("trip.yaml", File.ReadAllText(Scenario).Replace("commands: []", commands, StringComparison.Ordinal));
        using var session = ProductionSessions.Create(Gate3bScenarioConfiguration.Load(path), fixture.At("trip.jsonl"));
        session.RunUntil(new SimTime(5));
        var audit = new AuditReadView(session.QueryState());
        var host = new HostReadView(audit);
        Assert.False(EquipmentModule.Read(audit, Tool)!.CanAcceptWork);
        Assert.Empty(EapModule.Read(host)!.Alarms ?? []);
        Assert.Empty(MesModule.Read(host)!.Decisions);
        Assert.Equal("equipment-not-ready", Assert.Single(MesModule.Read(host)!.Waits).Rejection);
        session.RunUntil(new SimTime(9));
        var notified = new HostReadView(new AuditReadView(session.QueryState()));
        Assert.Equal("host-equipment-alarm", Assert.Single(MesModule.Read(notified)!.Waits).Rejection);
        var end = MesModule.Read(new HostReadView(new AuditReadView(session.Resume())))!;
        Assert.True(Assert.Single(end.Decisions).At.Microseconds > 10);
        Assert.Equal(LotState.Completed, Assert.Single(end.Lots).Status);
    }
}
