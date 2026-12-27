using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed record FaultInstance(string Id, EquipmentId Equipment, ChamberId? Chamber, string Cause,
    string RaisedBy, SimTime RaisedAt, string CommandId, string? CorrelationId, string? ControlId,
    ImmutableArray<WaferId> Wafers, long Version = 1, string? AcknowledgedBy = null, SimTime? AcknowledgedAt = null,
    string? ClearedBy = null, SimTime? ClearedAt = null, string? Reason = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PauseEvidence? Pause { get; init; }
}

public sealed record PauseEvidence(string Activity, long Version, SimTime Due, SimDuration Remaining, long JobVersion);
public sealed record FaultDecision(EquipmentId Equipment, string Id, long Version, string Reason,
    bool Confirmed, string Operator, ChamberId? Chamber, string Cause);

public sealed partial class EquipmentModule
{
    public const string Acknowledge = "equipment.acknowledge-fault";
    internal const string FaultRecorded = "EquipmentFaultRecorded";

    private static bool ValidDecision(CommandEnvelope command, FaultDecision d, FaultInstance? fault) =>
        fault is { ClearedAt: null } && fault.Id == d.Id && fault.Equipment == d.Equipment &&
        fault.Chamber == d.Chamber && fault.Cause == d.Cause && fault.Version == d.Version &&
        command.Target == d.Equipment.Value && d.Confirmed && !string.IsNullOrWhiteSpace(d.Reason) &&
        !string.IsNullOrWhiteSpace(d.Operator) && command.Source == "studio/" + d.Operator;

    private void AcknowledgeFault(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var decision = ReadPayload<FaultDecision>(command);
        var current = Read(view, decision.Equipment)?.FaultHistory?.SingleOrDefault(f => f.Id == decision.Id);
        if (current is null || current.AcknowledgedAt != null || !ValidDecision(command, decision, current))
        {
            draft.Reject("Missing, inactive or stale fault.");
            return;
        }
        Publish(draft, FaultRecorded, decision.Equipment, current with { Version = current.Version + 1,
            AcknowledgedBy = command.Source, AcknowledgedAt = view.Now, Reason = decision.Reason });
    }

    private static void TrackFault(CommandEnvelope command, SetFault request, IReadView view, ITransitionDraft draft,
        EquipmentState equipment, bool add)
    {
        var active = ReadJobs(view, request.Equipment).Active;
        if (add)
        {
            var ids = equipment.Robots.Where(r => r.Transfer != null).Select(r => r.Transfer!.Wafer)
                .Concat(equipment.Chambers.SelectMany(c => c.Work?.Wafers ?? []));
            if (active?.Stage is { } stage) ids = ids.Append(stage.Wafer);
            if (request.Chamber is { } affected && active?.Chamber != affected)
                ids = equipment.Chambers.Where(c => c.Definition.Id == affected).SelectMany(c => c.Work?.Wafers ?? []);
            var instance = new FaultInstance("fault/" + command.CommandId, request.Equipment, request.Chamber,
                request.Cause, command.Source, view.Now, command.CommandId, command.CorrelationId,
                active?.ControlId, [.. ids.Distinct()])
            {
                Pause = equipment.Environment != null && active != null &&
                    (request.Chamber == null || request.Chamber == active.Chamber)
                    ? CapturePause(equipment,active,view.Now) : null
            };
            Publish(draft, FaultRecorded, request.Equipment, instance);
        }
        else if (equipment.FaultHistory?.SingleOrDefault(f => f.Chamber == request.Chamber &&
                 f.Cause == request.Cause && f.ClearedAt == null) is { } fault)
            Publish(draft, FaultRecorded, request.Equipment, fault with { Version = fault.Version + 1,
                ClearedBy = command.Source, ClearedAt = view.Now, Reason = request.RecoveryReason ?? request.Cause });
    }

    private static string? ChamberEvidence(EquipmentState tool, ChamberState chamber,
        ImmutableArray<WaferId> work, MaterialState material)
    {
        var def = chamber.Definition;
        var owner = tool.Definition.Id;
        if (tool.Definition.Chambers.Count(c => c.Id == def.Id) != 1 ||
            !tool.Definition.Chambers.Any(c => c.Id == def.Id && c.Capacity == def.Capacity) ||
            tool.Chambers.Count(c => c.Definition.Id == def.Id) != 1)
            return "Unknown or inconsistent chamber definition";
        var occupants = material.Wafers.Where(w => IsChamberLocation(w.Location, owner, def.Id)).ToArray();
        if (occupants.Any(w => w.Location.Slot < 1 || w.Location.Slot > def.Capacity)) return "InvalidSlot";
        if (occupants.Any(w => !material.EquipmentPositions.Contains(w.Location))) return "Unregistered chamber slot";
        if (occupants.Select(w => w.Location.Slot).Distinct().Count() != occupants.Length) return "DuplicateOccupancy";
        if (work.IsDefaultOrEmpty) return "MissingWafer";
        if (occupants.Length > def.Capacity || work.Length > def.Capacity) return "CapacityExceeded";
        if (work.Distinct().Count() != work.Length || occupants.Length != work.Length ||
            !work.ToHashSet().SetEquals(occupants.Select(w => w.Id))) return "WorkManifestMismatch";
        if (work.Any(id => material.Wafers.Count(w => w.Id == id) != 1 ||
            tool.Robots.Any(r => r.Transfer?.Wafer == id) ||
            tool.Chambers.Any(c => c.Definition.Id != def.Id && c.Work?.Wafers.Contains(id) == true)))
            return "OwnershipMismatch";
        if (material.WaferReservations.Any(r => work.Contains(r.Wafer) || IsChamberLocation(r.Destination, owner, def.Id)))
            return "ReservationConflict";
        return null;
    }

    private bool RejectUnsafeUnlock(EquipmentState proposed, IReadView view, ITransitionDraft draft)
    {
        if (proposed.Environment != null && ReadJobs(view,proposed.Definition.Id).Active is { } current &&
            Read(view,proposed.Definition.Id) is { } original &&
            (!original.CanAcceptWork || original.Control != EquipmentControl.Remote ||
             original.Chambers.Any(c => c.Definition.Id == current.Chamber && !c.IsUsable)) &&
            PauseError(original,current,view) is { } conflict)
        {
            draft.Reject($"Engineering review required for {proposed.Definition.Id.Value}: {conflict}");
            return true;
        }
        if (!proposed.CanAcceptWork || _productionMode && proposed.Control != EquipmentControl.Remote) return false;
        if (!_productionMode)
        {
            foreach (var chamber in proposed.Chambers)
            {
                if (!chamber.IsUsable || chamber.Work is not { IsPaused:true, Kind:ChamberWorkKind.Process } work) continue;
                if (ChamberEvidence(proposed, chamber, work.Wafers, _material.Read(view)) is not { } error) continue;
                draft.Reject($"Engineering review required for {chamber.Definition.Id.Value}: {error}");
                return true;
            }
            return false;
        }
        if (RecoveryBlock(proposed, ReadJobs(view, proposed.Definition.Id), view) is not { } reason) return false;
        draft.Reject($"Engineering review required for {proposed.Definition.Id.Value}: {reason}");
        return true;
    }

    private string? RecoveryBlock(EquipmentState tool, EquipmentJobs jobs, IReadView view)
    {
        if (!tool.CanAcceptWork || tool.Control != EquipmentControl.Remote) return "Equipment unavailable or not Remote";
        var material = _material.Read(view);
        if (tool.Robots.Any(r => r.Definition.Vacuum) != (tool.Environment is not null))
            return "Missing or unexpected cluster environment";
        if (tool.Environment is { } env)
        {
            if (!env.MatchesStage(jobs.Active?.Stage is null ? null : jobs.Active.Phase) ||
                env.Permit is { } permit && (jobs.Active?.Operation != permit.Operation || jobs.Active?.Robot != permit.Robot))
                return "Cluster pressure or permit inconsistent with job";
            if (env.Permit != null && !tool.Robots.Any(r => r.Transfer is { } t && env.Matches(r.Definition, t)) ||
                env.Permit == null && env.Door != OpenDoor.Neither ||
                tool.Robots.Any(r => r.Transfer is { } t && !env.Matches(r.Definition, t)))
                return "Unconfirmed cluster transfer or door state";
            if (env.Pressure is Pressure.Pumping or Pressure.Venting &&
                (jobs.Active?.Stage is not { Location.Kind: WaferLocationKind.LoadLockSlot } stage ||
                 material.Wafers.Count(w => w.Location == stage.Location) != 1 ||
                 material.WaferReservations.Any(r => r.Destination == stage.Location || r.Wafer == stage.Wafer)))
                return "Pressure transition lacks exclusive load lock custody";
            if (tool.Chambers.Any(c => c.Work?.Kind == ChamberWorkKind.Process) &&
                env is not { Pressure: Pressure.Vacuum, Door: OpenDoor.Neither, Permit: null })
                return "Unsafe chamber isolation";
        }
        foreach (var chamber in tool.Chambers)
        {
            if (chamber.Work is not { Kind: ChamberWorkKind.Process } work) continue;
            if (ChamberEvidence(tool, chamber, work.Wafers, material) is { } error)
                return $"{error} at {chamber.Definition.Id.Value}";
            if (jobs.Active is { } job && job.Chamber == chamber.Definition.Id && job.Operation == work.OperationId)
                continue;
            if (!ReadBehavior(view, tool.Definition.Id).Batches.Any(batch =>
                batch.Status == SpecialRunStatus.Running && batch.Chamber == chamber.Definition.Id &&
                batch.Recipe == work.RecipeId && batch.Wafers.Select(w => w.Wafer).SequenceEqual(work.Wafers)))
                return "Process work has no matching job or batch";
        }
        if (jobs.Active is { } active)
        {
            var cj = jobs.ControlJobs.SingleOrDefault(c => c.Id == active.ControlId);
            if (cj is null || cj.Status != ControlJobStatus.Running ||
                !HasVerifiedCarrier(tool, view, material, cj.Carrier)) return "Control job or verified carrier unavailable";
            if (active.ProcessIndex < 0 || active.ProcessIndex >= cj.ProcessJobs.Length) return "Invalid process job index";
            var process = jobs.ProcessJobs.SingleOrDefault(p=>p.Id == cj.ProcessJobs[active.ProcessIndex]);
            if (process is null || process.ControlId != cj.Id || process.Carrier != cj.Carrier ||
                process.Status is ProcessJobStatus.Aborted or ProcessJobStatus.Failed ||
                process.Material.Any(m => m.Origin.Owner != cj.Carrier.Value || material.FindWafer(m.Wafer) is not { } w ||
                    (w.Location.Kind == WaferLocationKind.CarrierSlot ? w.Location != m.Origin :
                        w.Location.Owner != tool.Definition.Id.Value)) ||
                (process.Batch == true && process.Processed.Length > 0 ? 1 : process.Processed.Length) != (process.ProcessingRuns?.Length ?? 0)) return "Process manifest, custody or processing results inconsistent";
            if (active.WaferIndex < 0 || active.WaferIndex >= process.Material.Length ||
                process.Material.Select(m => m.Wafer).Distinct().Count() != process.Material.Length ||
                process.Material.Select(m => m.Origin).Distinct().Count() != process.Material.Length ||
                !process.Processed.SequenceEqual(process.Material.Take(process.Processed.Length).Select(m => m.Wafer)) ||
                (process.Batch == true
                    ? process.Processed.Length != 0 && process.Processed.Length != process.Material.Length
                    : process.Processed.Length < active.WaferIndex || process.Processed.Length > active.WaferIndex + 1) ||
                process.ProcessingRuns?.Any(string.IsNullOrWhiteSpace) == true ||
                process.ProcessingRuns?.Distinct().Count() != process.ProcessingRuns?.Length ||
                process.Interrupted is { Length: > 0 })
                return "Unverified processing outcome or work manifest";
            var scope = process.Material[active.WaferIndex];
            if (active.BoundaryPausedAt != null &&
                (material.FindWafer(scope.Wafer)?.Location is not { Kind: WaferLocationKind.LoadLockSlot } at ||
                 !PhysicalAddress(tool,material,at,scope,active.Chamber) ||
                 material.Wafers.Count(w=>w.Location==at)!=1 ||
                 material.WaferReservations.Any(r=>r.Wafer==scope.Wafer || r.Destination==at)))
                return "Load lock custody is not confirmed";
            if (tool.Environment?.Permit is { } lease && lease.Wafer != scope.Wafer ||
                active.Stage is { } dwell && dwell.Wafer != scope.Wafer)
                return "Transfer or dwell wafer differs from active job";
            if (tool.Environment != null && active.Stage is { } committed &&
                StageEvidence(tool, material, active, scope, committed, false) is { } invalid) return invalid;
            var processing = tool.Chambers.FirstOrDefault(c => c.Definition.Id == active.Chamber)?.Work;
            if (processing is { Kind: ChamberWorkKind.Process } &&
                (processing.RecipeId != process.RecipeId || processing.OperationId != active.Operation ||
                 (process.Batch == true
                     ? process.Processed.Length != 0 || !processing.Wafers.SequenceEqual(process.Material.Select(m => m.Wafer))
                     : processing.Wafers.Length != 1 || processing.Wafers[0] != scope.Wafer ||
                       process.Processed.Length != active.WaferIndex)))
                return "WorkManifestMismatch or unknown processing result";
            if (active.Phase is JobPhase.Vent or JobPhase.AtmosphereReady or JobPhase.BufferOut or JobPhase.NextWafer &&
                !process.Processed.Contains(scope.Wafer))
                return "Unknown processing outcome before wafer return";
            var carrier = material.FindCarrier(cj.Carrier)!;
            var verification = CurrentVerification(view, tool.Definition.Id, new(carrier.Location.Owner), material, cj.Carrier);
            // Serial jobs may remove only the active wafer. A batch also owns the
            // prefix already loaded into its numbered slots, including during reverse unload.
            if (process.Batch == true)
            {
                var assigned = tool.Chambers.SingleOrDefault(c => c.Definition.Id == active.Chamber);
                if (assigned == null || FindRecipe(assigned,process.RecipeId)?.Batch is not { } policy ||
                    process.Material.Length > policy.Maximum || process.Material.Length < policy.Minimum && !policy.Partial)
                    return "Batch capability mismatch";
                for (int i=0;i<process.Material.Length;i++)
                {
                    var member=process.Material[i];
                    var actual=material.FindWafer(member.Wafer)!.Location;
                    var slot=new WaferLocation(WaferLocationKind.ChamberSlot,tool.Definition.Id.Value,assigned.Definition.Id.Value,i+1);
                    if (i < active.WaferIndex && actual != slot || i > active.WaferIndex && actual != member.Origin ||
                        i == active.WaferIndex && actual != member.Origin && actual != slot &&
                        !tool.Robots.Any(r=>r.Transfer?.Wafer == member.Wafer))
                        return "Batch wafer is outside its assigned slot";
                }
            }
            var slots = material.Wafers.Where(w => w.Location.Kind == WaferLocationKind.CarrierSlot &&
                w.Location.Owner == cj.Carrier.Value).Select(w => w.Location.Slot).ToList();
            foreach (var item in process.Material)
            {
                var wafer = material.FindWafer(item.Wafer)!;
                if (item.Origin.Kind != WaferLocationKind.CarrierSlot || item.Origin.Slot < 1 ||
                    item.Origin.Slot > carrier.Capacity || material.Wafers.Count(w=>w.Id == item.Wafer) != 1)
                    return "Invalid carrier manifest";
                if (wafer.Location == item.Origin) continue;
                if (!material.EquipmentPositions.Contains(wafer.Location) ||
                    material.Wafers.Count(w => w.Location == wafer.Location) != 1)
                    return "Invalid or conflicting internal wafer position";
                if (item.Wafer != scope.Wafer && process.Batch != true) return "Unexpected missing carrier wafer";
                slots.Add(item.Origin.Slot);
            }
            if (slots.Distinct().Count() != slots.Count || verification.ExpectedSlots is not { } expected ||
                verification.ObservedSlots is not { } observed || !observed.Order().SequenceEqual(expected.Order()) ||
                !slots.Order().SequenceEqual(expected.Order()))
                return "Slot map conflicts with verified carrier and active transfer";
            if (active.Stage is { } stage && material.FindWafer(stage.Wafer)?.Location != stage.Location) return "Stage wafer not at expected location";
        }
        foreach (var robot in tool.Robots)
        {
            if (robot.Transfer is not { } t) continue;
            var error = tool.Environment != null
                ? ValidateFlight(tool, material, view, robot, t) : InFlightCustody(material,t);
            if (error != null) return error;
            if (!CanHandleLocation(tool,material,t.Destination)) return "TRANSFER_DESTINATION_UNAVAILABLE";
        }
        return null;
    }
}
