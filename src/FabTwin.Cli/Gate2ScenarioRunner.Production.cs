using System.Diagnostics;
using System.Text;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;

namespace FabTwin.Cli;

internal static partial class Gate2ScenarioRunner
{
    private const string ProductionModelVersion = "gate3b-production-v1";
    private const string ProductionInitializationSource = "gate3b-seed";
    private static readonly string[] ProductionReports = ["production-summary.json", "performance-baseline.json",
        "invariants-report.json", "dispatch-decisions.json", "route-history.json", "lot-history.json", "wafer-summary.json"];

    internal static int RunProduction(string scenarioPath, string journalPath, string[] options)
    {
        var reportDirectory = ReadReportOptions(journalPath, options, ProductionReports);
        var configuration = Gate3bScenarioConfiguration.Load(scenarioPath);
        var started = Stopwatch.GetTimestamp();
        var result = ExecuteModel(configuration.Logistics.Scenario, ProductionModelVersion,
            CanonicalJson.Hash(configuration), journalPath, configuration.Logistics.Fleet, configuration);
        var simulationWall = Stopwatch.GetElapsedTime(started);
        var audit = new Gate3bAudit();
        started = Stopwatch.GetTimestamp();
        var replay = ReplayModel(journalPath, ProductionModelVersion, fleetMode: true, audit.Observe, productionMode: true);
        var replayWall = Stopwatch.GetElapsedTime(started);
        if (CanonicalJson.Hash(result.Checkpoint) != CanonicalJson.Hash(replay.Checkpoint) || result.Position != replay.Position)
            throw new InvalidDataException("The production journal does not reproduce the online checkpoint.");
        return ReportProduction(result, audit, journalPath, reportDirectory, simulationWall, replayWall);
    }

    internal static int ReplayProduction(string journalPath, string[] options)
    {
        var reportDirectory = ReadReportOptions(journalPath, options, ProductionReports);
        var audit = new Gate3bAudit();
        var started = Stopwatch.GetTimestamp();
        var replay = ReplayModel(journalPath, ProductionModelVersion, fleetMode: true, audit.Observe, productionMode: true);
        return ReportProduction(replay, audit, journalPath, reportDirectory, null, Stopwatch.GetElapsedTime(started));
    }

    private static bool IsExternalProductionCommand(string type) =>
        type is MesCommands.Hold or MesCommands.ReleaseHold or MesCommands.Cancel;

    private static int ReportProduction(ScenarioRun result, Gate3bAudit audit, string journalPath, string? directory,
        TimeSpan? simulationWall, TimeSpan replayWall)
    {
        var checkpoint = result.Checkpoint;
        var mes = checkpoint.State.Get(MesModule.StateKey) is { } planning
            ? CanonicalJson.Deserialize<MesState>(planning) : null;
        var fleet = checkpoint.State.Get(FleetModule.StateKey) is { } traffic
            ? CanonicalJson.Deserialize<FleetState>(traffic) : null;
        var material = checkpoint.State.Get(MaterialModule.StateKey) is { } ledger
            ? CanonicalJson.Deserialize<MaterialState>(ledger) : MaterialState.Empty;
        var mcs = checkpoint.State.Get(McsModule.StateKey) is { } orders
            ? CanonicalJson.Deserialize<McsState>(orders) : McsState.Empty;
        var waits = fleet is null ? null : FleetReadiness.Analyze(fleet, material, checkpoint.Pending);
        var lots = mes?.Lots ?? [];
        bool equipmentRecovery = checkpoint.State.Values
            .Where(pair => pair.Key.StartsWith("equipment/", StringComparison.Ordinal))
            .Select(pair => CanonicalJson.Deserialize<EquipmentState>(pair.Value))
            .Any(tool => tool.Chambers.Any(chamber => chamber.Work?.IsPaused == true) ||
                tool.Robots.Any(robot => robot.Transfer?.IsPaused == true) ||
                tool.LoadPorts.Any(port => port.Recovery == PortRecovery.Required));
        bool productionUnfinished = lots.Any(lot => lot.Status is not (LotState.Completed or LotState.Cancelled or LotState.Failed));
        string status = mes is null || result.Diagnostics.RejectedInitializationCommands > 0 || !audit.Passed ? "fatalError"
            : equipmentRecovery || mcs.Orders.Any(order => order.Status == TransportOrderStatus.RecoveryRequired) ||
                fleet?.Executions.Any(execution => execution.Phase == FleetPhase.RecoveryRequired) == true ? "recoveryRequired"
            : waits is { HasClosedCycle: true } ? "deadlocked"
            : !checkpoint.Pending.IsEmpty ? "stoppedAtHorizon"
            : lots.Any(lot => lot.Status == LotState.Failed) ? "failed"
            : lots.Any(lot => lot.Status == LotState.Held) || waits is { WaitingForExternalInput: true } ? "waitingForExternalInput"
            : productionUnfinished || mcs.Orders.Any(order => !order.IsTerminal) ? "blocked"
            : "completed";

        var metrics = audit.DomainMetrics();
        var summary = CanonicalJson.Serialize(new
        {
            status,
            checkpoint.CommitSequence,
            nowMicroseconds = checkpoint.Now.Microseconds,
            pendingCount = checkpoint.Pending.Length,
            result.Diagnostics.RejectedCommands,
            result.Diagnostics.RejectedInitializationCommands,
            waferCount = material.Wafers.Length,
            carrierCount = material.Carriers.Length,
            lotCount = lots.Length,
            lots,
            visits = mes?.Visits ?? [],
            dispatchDecisions = mes?.Decisions ?? [],
            dispatchWaits = mes?.Waits ?? [],
            orders = mcs.Orders.Select(order => new { order.OrderId, order.Status, order.ExecutionId, order.Version, order.Destination }),
            custody = material.Carriers.Select(carrier => new { carrier.Id, carrier.Location, carrier.Version }),
            waitReport = waits,
            invariantsPassed = audit.Passed,
            metrics,
            stateHash = CanonicalJson.Hash(checkpoint.State),
            checkpointHash = CanonicalJson.Hash(checkpoint),
            journalHash = result.Position.Hash
        });
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, "production-summary.json"), summary);
            WriteReport(directory, "performance-baseline.json", new
            {
                journalBytes = new FileInfo(journalPath).Length,
                simulationWallMilliseconds = simulationWall?.TotalMilliseconds,
                replayAndAuditWallMilliseconds = replayWall.TotalMilliseconds,
                virtualMetrics = metrics
            });
            WriteReport(directory, "invariants-report.json", audit.InvariantReport);
            WriteReport(directory, "dispatch-decisions.json", new { decisions = mes?.Decisions ?? [], waits = mes?.Waits ?? [] });
            WriteReport(directory, "route-history.json", audit.RouteHistory);
            WriteReport(directory, "lot-history.json", lots.Select(lot => new
            {
                lot,
                visits = mes!.Visits.Where(visit => visit.LotId == lot.Definition.Id).OrderBy(visit => visit.Index)
            }));
            WriteReport(directory, "wafer-summary.json", audit.WaferSummary);
        }
        Console.WriteLine(Encoding.UTF8.GetString(summary));
        return status switch { "completed" => 0, "fatalError" => 1, _ => 4 };
    }
}
