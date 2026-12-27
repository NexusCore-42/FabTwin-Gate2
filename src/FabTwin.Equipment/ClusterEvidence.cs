using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using K = FabTwin.Contracts.Gate2.WaferLocationKind;

namespace FabTwin.Equipment;

public sealed partial class EquipmentModule
{
    // The job points at the *arrival* phase as soon as a robot owns the wafer.
    // Reconstruct the intended edge independently of the permit and transfer.
    private static JobPhase? Arrival(JobPhase current) => current switch
    {
        JobPhase.ChooseResources or JobPhase.Load => JobPhase.BufferIn,
        JobPhase.BufferIn => JobPhase.Align,
        JobPhase.Align => JobPhase.PumpDown,
        JobPhase.VacuumReady => JobPhase.Process,
        JobPhase.Return => JobPhase.Vent,
        JobPhase.AtmosphereReady => JobPhase.BufferOut,
        JobPhase.BufferOut => JobPhase.NextWafer,
        _ => null
    };

    private static bool PhysicalAddress(EquipmentState tool, MaterialState material, WaferLocation p,
        JobMaterial scope, ChamberId? assigned)
    {
        if (p.Slot < 1) return false;
        if (p.Kind == K.CarrierSlot)
            return p == scope.Origin && CanHandleLocation(tool, material, p);
        if (p.Owner != tool.Definition.Id.Value || !material.EquipmentPositions.Contains(p)) return false;
        return p.Kind switch
        {
            K.ChamberSlot => assigned?.Value == p.Position && tool.Definition.Chambers.Any(c =>
                c.Id == assigned && p.Slot <= c.Capacity) && tool.Chambers.Any(c => c.Definition.Id == assigned &&
                    p.Slot <= c.Definition.Capacity),
            K.RobotEndEffector => tool.Definition.Robots.Any(r => r.Id.Value == p.Position && p.Slot <= r.EndEffectors),
            _ => tool.Definition.Modules.Any(m => m.Kind == p.Kind && m.Id == p.Position &&
                m.StageDuration.HasValue && p.Slot <= m.Capacity)
        };
    }

    private static string? TransferEvidence(EquipmentState tool, MaterialState material, JobExecution job,
        JobMaterial scope, RobotState arm, WaferTransfer transfer, bool picking)
    {
        var def = arm.Definition;
        var id = tool.Definition.Id.Value;
        if (tool.Environment is not { } env || !tool.Definition.Robots.Contains(def) ||
            job.Robot != def.Id || job.Chamber is null || transfer.Wafer != scope.Wafer ||
            transfer.Source is not { } from || transfer.Destination is not { } to ||
            string.IsNullOrWhiteSpace(transfer.OperationId) || transfer.ReservationId != $"equipment-wafer/{transfer.OperationId}")
            return "TRANSFER_CONTEXT_MISMATCH";
        if (!PhysicalAddress(tool,material,from,scope,job.Chamber)) return "TRANSFER_SOURCE_OUTSIDE_TOOL";
        if (!PhysicalAddress(tool,material,to,scope,job.Chamber)) return "TRANSFER_DESTINATION_OUTSIDE_TOOL";
        if (transfer.Effector != new WaferLocation(K.RobotEndEffector,id,def.Id.Value,1) ||
            !PhysicalAddress(tool,material,transfer.Effector,scope,job.Chamber)) return "TRANSFER_EFFECTOR_MISMATCH";
        var destinationPhase = (from.Kind,to.Kind) switch
        {
            (K.CarrierSlot,K.BufferSlot) => JobPhase.BufferIn,
            (K.BufferSlot,K.AlignerSlot) => JobPhase.Align,
            (K.AlignerSlot,K.LoadLockSlot) => JobPhase.PumpDown,
            (K.LoadLockSlot,K.ChamberSlot) => JobPhase.Process,
            (K.ChamberSlot,K.LoadLockSlot) => JobPhase.Vent,
            (K.LoadLockSlot,K.BufferSlot) => JobPhase.BufferOut,
            (K.BufferSlot,K.CarrierSlot) => JobPhase.NextWafer,
            _ => (JobPhase?)null
        };
        if (destinationPhase is null || destinationPhase != (picking ? Arrival(job.Phase) : job.Phase) ||
            LockEnvironment.RequiredDoor(def.Vacuum,from.Kind,to.Kind) is null)
            return "TRANSFER_ROUTE_NOT_ALLOWED";
        if (picking) return env.Allows(def.Vacuum,from.Kind,to.Kind) ? null : "TRANSFER_PERMIT_MISMATCH";
        if (job.Stage != null || job.Operation != transfer.OperationId || !env.Matches(def,transfer) ||
            tool.Robots.Count(r => r.Transfer != null) != 1) return "TRANSFER_PERMIT_MISMATCH";
        return InFlightCustody(material,transfer);
    }

    private static string? InFlightCustody(MaterialState material, WaferTransfer t)
    {
        if (t.EngineeringHold || material.Wafers.Count(w => w.Id == t.Wafer) != 1 ||
            material.FindWafer(t.Wafer) is not { } wafer || wafer.Location != t.Effector ||
            wafer.Version != t.WaferVersion || material.Wafers.Count(w => w.Location == t.Effector) != 1 ||
            material.Wafers.Any(w => w.Location == t.Destination))
            return "WAFER_CUSTODY_CONFLICT";
        if (!material.WaferReservations.Any(r => r.Id == t.ReservationId))
            return "RESERVATION_MISSING";
        if (material.WaferReservations.Count(r => r.Id == t.ReservationId || r.Wafer == t.Wafer ||
            r.Destination == t.Destination) != 1 ||
            !material.WaferReservations.Contains(new WaferReservation(t.ReservationId,t.Wafer,t.Destination)))
            return "RESERVATION_CONFLICT";
        return null;
    }

    private string? ValidateFlight(EquipmentState tool, MaterialState material, IReadView view,
        RobotState robot, WaferTransfer transfer)
    {
        var jobs = ReadJobs(view,tool.Definition.Id);
        if (jobs.Active is not { } active ||
            jobs.ControlJobs.SingleOrDefault(c => c.Id == active.ControlId) is not { Status: ControlJobStatus.Running } cj ||
            (uint)active.ProcessIndex >= (uint)cj.ProcessJobs.Length ||
            jobs.ProcessJobs.SingleOrDefault(p => p.Id == cj.ProcessJobs[active.ProcessIndex]) is not { Status: ProcessJobStatus.Running } pj ||
            pj.ControlId != cj.Id || pj.Carrier != cj.Carrier || (uint)active.WaferIndex >= (uint)pj.Material.Length ||
            pj.Material[active.WaferIndex].Origin.Owner != cj.Carrier.Value ||
            !CanHandleLocation(tool,material,pj.Material[active.WaferIndex].Origin) ||
            material.FindCarrier(cj.Carrier) is not { } carrier ||
            CurrentVerification(view,tool.Definition.Id,new(carrier.Location.Owner),material,cj.Carrier) is not
                { CarrierVerified: true, SlotMapVerified: true, AccessGranted: true })
            return "TRANSFER_CONTEXT_MISMATCH";
        return TransferEvidence(tool,material,active,pj.Material[active.WaferIndex],robot,transfer,false);
    }

    private static string? StageEvidence(EquipmentState tool, MaterialState material, JobExecution active,
        JobMaterial scope, InternalStage stage, bool starting)
    {
        var kind = active.Phase switch
        {
            JobPhase.BufferIn or JobPhase.BufferOut => K.BufferSlot,
            JobPhase.Align => K.AlignerSlot,
            JobPhase.PumpDown or JobPhase.Vent => K.LoadLockSlot,
            _ => (K?)null
        };
        if (stage.Location is not { } at || at.Kind != kind ||
            !PhysicalAddress(tool,material,at,scope,active.Chamber) ||
            !tool.Definition.Modules.Any(m => m.Id == at.Position && m.Kind == kind && m.StageDuration == stage.Duration))
            return "STAGE_MODULE_MISMATCH";
        if (stage.Wafer != scope.Wafer || material.FindWafer(scope.Wafer)?.Location != at ||
            material.Wafers.Count(w => w.Location == at) != 1 ||
            material.WaferReservations.Any(r => r.Wafer == stage.Wafer || r.Destination == at))
            return "STAGE_LOCATION_MISMATCH";
        if (tool.Environment is not { Door: OpenDoor.Neither, Permit: null } env ||
            tool.Robots.Any(r => r.Transfer != null) || tool.Chambers.Any(c => c.Work != null))
            return "STAGE_ACTIVITY_CONFLICT";
        if (starting && kind == K.LoadLockSlot)
            return env.CanCycleTo(active.Phase == JobPhase.PumpDown ? Pressure.Pumping : Pressure.Venting)
                ? null : "STAGE_ENVIRONMENT_MISMATCH";
        return env.MatchesStage(active.Phase) ? null : "STAGE_ENVIRONMENT_MISMATCH";
    }

    private static PauseEvidence? CapturePause(EquipmentState tool, JobExecution job, SimTime now)
    {
        PauseEvidence Stamp(string name, long version, SimTime due, SimDuration remaining, bool paused) =>
            new(name, paused ? version : checked(version+1), due, paused ? remaining : TimeLeft(due,now),
                job.Stage != null && !paused ? checked(job.Version+1) : job.Version);
        if (job.Stage is { } s) return Stamp("stage/"+job.Phase,job.Version,s.Due,s.Remaining,s.IsPaused);
        if (tool.Robots.FirstOrDefault(r=>r.Transfer != null)?.Transfer is { } t)
            return Stamp(t.OperationId,t.Version,t.Due,t.Remaining,t.IsPaused);
        if (tool.Chambers.FirstOrDefault(c=>c.Definition.Id==job.Chamber)?.Work is { } w)
            return Stamp(w.OperationId,w.Version,w.Due,w.Remaining,w.IsPaused);
        if (job.Phase is JobPhase.VacuumReady or JobPhase.AtmosphereReady)
        {
            var version = job.BoundaryPausedAt == null ? checked(job.Version + 1) : job.Version;
            return new("boundary/" + job.Phase, version, job.BoundaryPausedAt ?? now, new(0), version);
        }
        return null;
    }

    private string? PauseError(EquipmentState tool, JobExecution job, IReadView view)
    {
        var stamp = tool.FaultHistory?.LastOrDefault(f => f.ControlId == job.ControlId && f.Pause != null)?.Pause;
        if (job.BoundaryPausedAt != null)
        {
            if (job.Phase is not (JobPhase.VacuumReady or JobPhase.AtmosphereReady) ||
                job.Stage != null || job.Operation != null || job.BoundaryPausedAt > view.Now ||
                tool.Environment is not { Door: OpenDoor.Neither, Permit: null } env ||
                env.Pressure != (job.Phase == JobPhase.VacuumReady ? Pressure.Vacuum : Pressure.Atmosphere) ||
                tool.Robots.Any(r => r.Transfer != null) || tool.Chambers.Any(c => c.Work != null) ||
                stamp == null || stamp != CapturePause(tool, job, view.Now))
                return "INVALID_LOAD_LOCK_BOUNDARY";
            return null;
        }
        var robots = tool.Robots.Where(r=>r.Transfer!=null).ToArray();
        var chamber = tool.Chambers.FirstOrDefault(c=>c.Definition.Id==job.Chamber);
        if (robots.Length + (job.Stage == null ? 0 : 1) + (chamber?.Work == null ? 0 : 1) != 1 ||
            stamp == null || job.Version <= 0 || job.Version == long.MaxValue)
            return "RECOVERY_PLAN_INCOMPLETE";
        SimDuration duration;
        if (robots.FirstOrDefault() is { Transfer: { } t } arm)
        {
            if (ValidateFlight(tool,_material.Read(view),view,arm,t) is { } failure) return failure;
            if (!t.IsPaused || !t.CustodyUnverified) return "TRANSFER_PAUSE_INCONSISTENT";
            duration = arm.Definition.TransferDuration;
        }
        else if (job.Stage is { } s)
        {
            if (!s.IsPaused) return "STAGE_PAUSE_INCONSISTENT";
            duration = s.Duration;
        }
        else
        {
            var w = chamber!.Work!;
            if (!w.IsPaused || job.Operation != w.OperationId ||
                FindRecipe(chamber,w.RecipeId) is not { } recipe) return "WORK_PAUSE_INCONSISTENT";
            if (w.Kind == ChamberWorkKind.Setup) duration = recipe.SetupDuration;
            else if (recipe.Phases is { } phases && (uint)w.PhaseIndex < (uint)phases.Length)
                duration = phases[w.PhaseIndex].Duration;
            else if (recipe.Phases == null && w.PhaseIndex == 0)
            {
                var jobs = ReadJobs(view,tool.Definition.Id);
                var control = jobs.ControlJobs.SingleOrDefault(c => c.Id == job.ControlId);
                if (control == null || (uint)job.ProcessIndex >= (uint)control.ProcessJobs.Length)
                    return "WORK_JOB_INVALID";
                var process = jobs.ProcessJobs.SingleOrDefault(p => p.Id == control.ProcessJobs[job.ProcessIndex]);
                if (process == null || process.ControlId != control.Id || process.RecipeId != w.RecipeId ||
                    w.Wafers.Any(id => !process.Material.Any(m => m.Wafer == id)))
                    return "WORK_JOB_INVALID";
                var bound = process.Snapshot;
                if (view.Get(RecipeState.Key) is { } data)
                {
                    var release = CanonicalJson.Deserialize<RecipeState>(data).Find(process.RecipeId);
                    if (bound == null || bound.ProcessJobId != process.Id || bound.ControlJobId != control.Id ||
                        bound.Body.Equipment != tool.Definition.Id.Value || bound.Body.Chamber != chamber.Definition.Id.Value ||
                        release?.Body != bound.Body || bound.Digest != process.RequestedDigest ||
                        bound.Digest != CanonicalJson.Hash(bound.Body) || !InWindow(recipe,bound.Body.DurationUs))
                        return "WORK_SNAPSHOT_INVALID";
                }
                else if (bound != null) return "WORK_SNAPSHOT_INVALID";
                duration = EffectiveDuration(recipe,bound);
            }
            else return "WORK_PHASE_INVALID";
        }
        if (stamp.Version is <= 0 or long.MaxValue || stamp != CapturePause(tool,job,view.Now) ||
            stamp.Remaining.Microseconds > duration.Microseconds ||
            stamp.Remaining.Microseconds > long.MaxValue - view.Now.Microseconds)
            return "REMAINING_TIME_INVALID";
        return null;
    }
}
