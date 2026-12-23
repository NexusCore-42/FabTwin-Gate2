using System.Diagnostics;
using System.Text.Json;
using FabTwin.Cim.Mes;

using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Amhs;
using FabTwin.Equipment;
using FabTwin.Material;
using FabTwin.Persistence;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Cli;

public static class ProductionStateClassifier
{
    public sealed record Block(string Lot, string? Equipment, string Reason, string Action);
    public sealed record Summary(string State, int Created, int Released, int InProduction, int Completed,
        int Failed, int Held, int AwaitingDisposition, int ProgressCapable, int Waiting, List<Block> Blockers);

    public static Summary Evaluate(SimulationCheckpoint c, bool horizon = false)
    {
        if (c.State.Get(MesModule.StateKey) is not { } raw)
            return new("Initializing",0,0,0,0,0,0,0,0,0,[]);
        var mes = CanonicalJson.Deserialize<MesState>(raw);
        var fleet = c.State.Get(FleetModule.StateKey) is { } fleetData ? CanonicalJson.Deserialize<FleetState>(fleetData) : null;
        var blocks = new List<Block>();
        var running = 0;
        var waiting = 0;
        int Count(LotState state) => mes.Lots.Count(l => l.Status == state);
        var cases = mes.RecoveryCases?.Count(r => r.Status == CaseStatus.AwaitingDisposition) ?? 0;
        var tools = new Dictionary<string,EquipmentState?>();
        EquipmentState? ReadTool(string id)
        {
            if (!tools.TryGetValue(id, out var tool))
                tools[id] = tool = c.State.Get("equipment/" + id) is { } json ? CanonicalJson.Deserialize<EquipmentState>(json) : null;
            return tool;
        }
        foreach (var lot in mes.Lots)
        {
            if (lot.Status is LotState.Created or LotState.Cancelled or LotState.Completed or LotState.Failed) continue;
            var key = lot.Definition.Id;
            var visit = mes.Visits.FirstOrDefault(v => v.Id == lot.CurrentVisitId);
            var id = visit?.Equipment?.Value;
            if (lot.Status == LotState.Held)
            {
                blocks.Add(new(key,id,lot.Reason ?? "Held","Review MES disposition"));
                continue;
            }
            var execution = fleet?.Executions.FirstOrDefault(e => e.Demand.Carrier == lot.Definition.Carrier &&
                e.Phase is not (FleetPhase.Completed or FleetPhase.Cancelled or FleetPhase.Failed));
            if (execution?.Phase == FleetPhase.RecoveryRequired)
            {
                blocks.Add(new(key,id,execution.Failure ?? execution.VehicleId,"Recover transport " + execution.Id));
                continue;
            }
            if (id == null)
            {
                var route = mes.Routes.FirstOrDefault(r => r.Id == lot.Definition.RouteId && r.Revision == lot.Definition.RouteRevision);
                var group = route?.Operations.FirstOrDefault(o => visit == null || o.Id == visit.OperationId)?.EquipmentGroup;
                var candidates = mes.Tools.Where(t => t.Group == group).ToArray();
                if (candidates.Length > 0 && candidates.All(t => ReadTool(t.Equipment.Value) is { } resource &&
                    (!resource.CanAcceptWork || resource.Control != EquipmentControl.Remote)))
                    blocks.Add(new(key,null,"No available tool in " + group,"Review interlocks and custody"));
                else if (mes.Waits.Any(w => w.LotId == key)) waiting++;
                else if (candidates.Any(t=>ReadTool(t.Equipment.Value) is { CanAcceptWork:true, Control:EquipmentControl.Remote } &&
                    !mes.Visits.Any(v=>v.Equipment == t.Equipment && v.Status is not (VisitState.Completed or VisitState.Cancelled or VisitState.Failed)))) running++;
                else waiting++;
                continue;
            }
            if (visit!.Status is not (VisitState.AwaitingOutbound or VisitState.ReadyToUnload) && ReadTool(id) is { } tool)
            {
                var active = c.State.Get("device-jobs/" + id) is { } jobs
                    ? CanonicalJson.Deserialize<EquipmentJobs>(jobs).Active : null;
                var reasons = tool.Faults.AsEnumerable().Concat(tool.Chambers
                    .Where(ch => ch.Definition.Id == active?.Chamber || ch.Work?.IsPaused == true)
                    .SelectMany(ch => ch.Faults)).ToList();
                if (!tool.CanAcceptWork || tool.Control != EquipmentControl.Remote)
                    reasons.Add($"{tool.Health} / {tool.Maintenance} / {tool.Control}");
                if (active?.Stage?.IsPaused == true || tool.Robots.Any(r => r.Transfer?.IsPaused == true) ||
                    tool.Chambers.Any(ch => ch.Work?.IsPaused == true)) reasons.Add("Paused work");
                if (reasons.Count > 0)
                {
                    blocks.Add(new(key,id,string.Join(", ", reasons),"Review interlocks and custody"));
                    continue;
                }
                if (active != null)
                {
                    if (c.Pending.Any(item => Matches(item.Command, id, active, tool))) running++;
                    continue;
                }
            }
            if (execution != null && fleet!.Vehicles.Any(v=>v.ExecutionId==execution.Id && v.Health==FleetHealth.Available &&
                v.Motion is not (FleetMotion.WaitingForTraffic or FleetMotion.RecoveryRequired)) ||
                c.Pending.Any(p=>p.Command.CorrelationId == visit.Id && p.Command.Type.StartsWith("mes.",StringComparison.Ordinal))) running++;
            else if (execution != null || mes.Waits.Any(w=>w.LotId==key)) waiting++;
        }
        var failed = Count(LotState.Failed);
        var created = Count(LotState.Created);
        var held = Count(LotState.Held);
        string Classify()
        {
            if (running > 0 && (blocks.Count > 0 || failed > 0 || cases > 0)) return "PartiallyRunning";
            if (cases > 0) return "AwaitingDisposition";
            if (blocks.Count > held) return "RecoveryRequired";
            if (held > 0) return "Held";
            if (failed > 0) return "Failed";
            // Standalone MCS orders can remain after the last production lot.
            if (running == 0 && fleet is not null && c.State.Get(MaterialModule.StateKey) is { } ledger)
            {
                var report = FleetReadiness.Analyze(fleet, CanonicalJson.Deserialize<MaterialState>(ledger), c.Pending, c.Now);
                if (report.HasClosedCycle) return "Deadlocked";
                if (report.WaitingForExternalInput) return "WaitingForExternalInput";
                if (report.HasReleaseScheduled && mes.Lots.IsEmpty) return "ResourceBlocked";
            }
            if (mes.Lots.All(l=>l.Status is LotState.Completed or LotState.Cancelled or LotState.Created))
                return created>0 || mes.Lots.IsEmpty ? "WaitingForExternalInput" : "Completed";
            if (horizon && !c.Pending.IsEmpty) return "StoppedAtHorizon";
            if (running > 0) return "ProductionRunning";
            return waiting>0 ? "ResourceBlocked" : "Stalled";
        }
        return new(Classify(),created,Count(LotState.Released),Count(LotState.InProduction),Count(LotState.Completed),
            failed,held,cases,running,waiting,blocks);
    }

    private static bool Matches(CommandEnvelope command, string id, JobExecution job, EquipmentState tool)
    {
        if (command.Target != id || command.Payload.ValueKind != JsonValueKind.Object ||
            !command.Payload.TryGetProperty("version",out var v) || !v.TryGetInt64(out var version)) return false;
        if (command.Type == "equipment.advance-job")
            return job.Version == version && command.Payload.GetProperty("controlId").GetString() == job.ControlId &&
                (job.Stage == null || job.Stage.Due == command.Due);
        if (!command.Payload.TryGetProperty("operationId",out var op) || op.GetString()!=job.Operation) return false;
        return command.Type switch
        {
            EquipmentCommands.CompleteTransfer => tool.Robots.Any(r=>r.Transfer is { IsPaused:false } t &&
                t.OperationId == job.Operation && t.Version == version && t.Due == command.Due),
            EquipmentCommands.Finish => tool.Chambers.Any(ch=>ch.Work is { IsPaused:false } w &&
                w.OperationId == job.Operation && w.Version == version && w.Due == command.Due),
            _ => false
        };
    }
}
