using System.Diagnostics;
using System.Text;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Material;

namespace FabTwin.Cli;

internal static partial class Gate2ScenarioRunner
{
    private const string FleetModelVersion = "gate3a-mcs-fleet-v1";
    private const string FleetInitializationSource = "gate3a-seed";

    internal static int RunFleet(string scenarioPath, string journalPath, string[] options)
    {
        var reportDirectory = ReadReportOptions(journalPath, options);
        var configuration = Gate3aScenarioConfiguration.Load(scenarioPath);
        var started = Stopwatch.GetTimestamp();
        var result = ExecuteModel(configuration.Scenario, FleetModelVersion, CanonicalJson.Hash(configuration),
            journalPath, configuration.Fleet);
        var wallTime = Stopwatch.GetElapsedTime(started);
        var audit = new Gate3aAudit();
        var replay = ReplayModel(journalPath, FleetModelVersion, fleetMode: true, audit.Observe);
        if (CanonicalJson.Hash(result.Checkpoint) != CanonicalJson.Hash(replay.Checkpoint) || result.Position != replay.Position)
            throw new InvalidDataException("The fleet journal does not reproduce the online checkpoint.");
        return ReportFleet(result, audit, journalPath, reportDirectory, wallTime, "run");
    }

    internal static int ReplayFleet(string journalPath, string[] options)
    {
        var reportDirectory = ReadReportOptions(journalPath, options);
        var started = Stopwatch.GetTimestamp();
        var audit = new Gate3aAudit();
        var replay = ReplayModel(journalPath, FleetModelVersion, fleetMode: true, audit.Observe);
        return ReportFleet(replay, audit, journalPath, reportDirectory, Stopwatch.GetElapsedTime(started), "replay");
    }

    private static bool IsExternalFleetCommand(string type) =>
        type is FleetCommands.SetHealth or FleetCommands.SetEndpoint or FleetCommands.Recover;

    private static bool IsExternalMcsCommand(string type) =>
        type is McsCommands.Request or McsCommands.Cancel or McsCommands.Redirect or McsCommands.Reassign;

    private static int ReportFleet(ScenarioRun result, Gate3aAudit audit, string journalPath, string? reportDirectory,
        TimeSpan wallTime, string operation)
    {
        var checkpoint = result.Checkpoint;
        var material = checkpoint.State.Get(MaterialModule.StateKey) is { } ledger
            ? CanonicalJson.Deserialize<MaterialState>(ledger) : MaterialState.Empty;
        var fleet = checkpoint.State.Get(FleetModule.StateKey) is { } fleetState
            ? CanonicalJson.Deserialize<FleetState>(fleetState) : null;
        var orders = (checkpoint.State.Get(McsModule.StateKey) is { } mcsState
            ? CanonicalJson.Deserialize<McsState>(mcsState) : McsState.Empty).Orders;
        var executions = fleet?.Executions ?? [];
        var waitReport = fleet is null ? null : FleetReadiness.Analyze(fleet, material, checkpoint.Pending, checkpoint.Now);
        bool unfinished = orders.Any(order => !order.IsTerminal) || !material.CarrierReservations.IsEmpty ||
            executions.Any(execution => execution.Phase is not (FleetPhase.Completed or FleetPhase.Cancelled or FleetPhase.Failed));
        string status = result.Diagnostics.RejectedInitializationCommands > 0 || fleet is null || !audit.Passed ? "fatalError"
            : orders.Any(order => order.Status == TransportOrderStatus.RecoveryRequired) ||
                executions.Any(execution => execution.Phase == FleetPhase.RecoveryRequired) ? "recoveryRequired"
            : waitReport is { HasClosedCycle: true } ? "deadlocked"
            : !checkpoint.Pending.IsEmpty ? "stoppedAtHorizon"
            : waitReport is { WaitingForExternalInput: true } ? "waitingForExternalInput"
            : unfinished ? "blocked"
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
            carrierCount = material.Carriers.Length,
            waferCount = material.Wafers.Length,
            vehicleCount = fleet?.Vehicles.Length ?? 0,
            vehicles = fleet?.Vehicles.Select(vehicle => new
                { vehicle.Id, vehicle.Node, vehicle.Segment, vehicle.Health, vehicle.Motion, vehicle.ExecutionId, vehicle.Version }),
            orderCount = orders.Length,
            orders = orders.Select(order => new
            {
                order.OrderId, order.Demand.Carrier, order.Demand.Source, order.Destination, order.Demand.Priority,
                order.Status, order.ExecutionId, order.CorrelationId, order.Version, order.FailureReason,
                requestedAtMicroseconds = order.RequestedAt.Microseconds,
                finishedAtMicroseconds = order.FinishedAt?.Microseconds
            }),
            executions = executions.Select(execution => new
                { execution.Id, execution.Demand.OrderId, execution.VehicleId, execution.Phase, execution.Version }),
            storageWaits = waitReport?.Storage ?? [],
            waitReport,
            invariantsPassed = audit.Passed,
            metrics,
            stateHash = CanonicalJson.Hash(checkpoint.State),
            checkpointHash = CanonicalJson.Hash(checkpoint),
            journalHash = result.Position.Hash
        });
        if (reportDirectory is not null)
        {
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllBytes(Path.Combine(reportDirectory, "simulation-summary.json"), summary);
            WriteReport(reportDirectory, "invariants-report.json", audit.InvariantReport);
            WriteReport(reportDirectory, "wait-for.json", waitReport);
            WriteReport(reportDirectory, "performance-baseline.json", new
            {
                operation,
                executionWallMilliseconds = wallTime.TotalMilliseconds,
                journalBytes = new FileInfo(journalPath).Length,
                virtualMetrics = metrics
            });
        }
        Console.WriteLine(Encoding.UTF8.GetString(summary));
        return status switch
        {
            "completed" => 0,
            "fatalError" => 1,
            _ => 4
        };
    }

    private static void WriteReport<T>(string directory, string fileName, T value) =>
        File.WriteAllBytes(Path.Combine(directory, fileName), CanonicalJson.Serialize(value));

    private static string? ReadReportOptions(string journalPath, string[] options, string[]? reportNames = null)
    {
        if (options.Length == 0)
            return null;
        if (options is not ["--report-dir", { Length: > 0 } output])
            throw new ArgumentException("Only the optional --report-dir <path> is accepted.");
        var directory = Path.GetFullPath(output);
        var journal = Path.GetFullPath(journalPath);
        foreach (var report in reportNames ?? ["simulation-summary.json", "invariants-report.json", "wait-for.json", "performance-baseline.json"])
        {
            if (string.Equals(journal, Path.Combine(directory, report), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A report file cannot overwrite the simulation journal.");
        }
        return directory;
    }
}
