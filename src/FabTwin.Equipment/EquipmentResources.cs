using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed partial class EquipmentModule
{
    private void ChangeFault(CommandEnvelope command, SetFault request, IReadView view, ITransitionDraft draft, bool add)
    {
        if (Read(view, request.Equipment) is not { } equipment || string.IsNullOrWhiteSpace(request.Cause))
        {
            draft.Reject("Unknown equipment or missing fault cause.");
            return;
        }

        var chamber = request.Chamber is { } chamberId
            ? equipment.Chambers.FirstOrDefault(item => item.Definition.Id == chamberId)
            : null;
        if (request.Chamber is not null && chamber is null)
        {
            draft.Reject("Unknown chamber.");
            return;
        }

        // Only preconfigured availability rules can use the legacy cause-based payload.
        if (!add && request.Decision is { } decision)
        {
            var incident = equipment.FaultHistory?.SingleOrDefault(f => f.Id == decision.Id);
            if (!ValidDecision(command, decision, incident) || request.Equipment != decision.Equipment ||
                request.Chamber != decision.Chamber || request.Cause != decision.Cause ||
                request.RecoveryReason != decision.Reason)
            {
                draft.Reject("Stale or invalid recovery decision.");
                return;
            }
        }
        else if (!add && _productionMode && !(command.Phase == EventPhase.Availability &&
            (command.Source == "gate3b-scenario" || command.Source == "engineering-scenario" && command.CausationId != null)))
        {
            draft.Reject("A confirmed fault instance decision is required.");
            return;
        }
        // Interactive cluster recovery requires a separate acknowledgement, even between transfers.
        // Preconfigured legacy clear rules remain valid only outside a custody transfer.
        if (!add && equipment.Environment is {} environment &&
            (environment.Permit != null || request.Decision != null) && (request.Decision is null ||
            equipment.FaultHistory?.SingleOrDefault(f => f.Id == request.Decision.Id)?.AcknowledgedAt is null))
        {
            draft.Reject("Verify cluster custody and acknowledge the fault instance before clearing it.");
            return;
        }
        var priorFaults = chamber?.Faults ?? equipment.Faults;
        if (priorFaults.Contains(request.Cause, StringComparer.Ordinal) == add)
        {
            draft.Reject(add ? "Fault cause is already active." : "Fault cause is not active.");
            return;
        }
        var faults = add
            ? priorFaults.Add(request.Cause).Sort(StringComparer.Ordinal)
            : priorFaults.Remove(request.Cause);
        if (!add)
        {
            var proposed = chamber is null ? equipment with { Faults = faults } : equipment with
                { Chambers = equipment.Chambers.Replace(chamber, chamber with { Faults = faults }) };
            if (RejectUnsafeUnlock(proposed, view, draft)) return;
        }
        if (chamber is null)
        {
            equipment = equipment with { Faults = faults };
            Publish(draft, EquipmentFacts.EquipmentFaultChanged, request.Equipment, new EquipmentFaultsChanged(request.Equipment, faults));
        }
        else
        {
            var changed = chamber with { Faults = faults };
            equipment = equipment with { Chambers = equipment.Chambers.Replace(chamber, changed) };
            PublishChamber(draft, add ? EquipmentFacts.ChamberFaultRaised : EquipmentFacts.ChamberFaultCleared,
                request.Equipment, changed);
        }

        if (_productionMode)
        {
            TrackFault(command, request, view, draft, equipment, add);
            var alarm = new AlarmObservation(request.Equipment, request.Chamber, request.Cause, add,
                checked(view.StateVersion + 1), view.Now);
            _reportPublisher?.StageReport(view, draft, new EquipmentNotification(
                FormattableString.Invariant($"alarm/{request.Equipment.Value}/{alarm.Version}")) { Alarm = alarm });
        }
        ReconcileWork(request, equipment, view, draft, add);
    }

    private void ReconcileWork(SetFault request, EquipmentState equipment, IReadView view, ITransitionDraft draft, bool add)
    {
        var jobs = ReadJobs(view, request.Equipment);
        if (!add && _productionMode && RecoveryBlock(equipment, jobs, view) != null) return;
        // A pressure transition can finish one delta before the transfer starts.
        // Invalidate the queued step and resume it exactly once after the last blocker clears.
        if (equipment.Environment is not null &&
            jobs.Active is { Phase: JobPhase.VacuumReady or JobPhase.AtmosphereReady, Stage: null } boundary &&
            (request.Chamber == null || request.Chamber == boundary.Chamber) &&
            (add ? boundary.BoundaryPausedAt == null : boundary.BoundaryPausedAt != null &&
                equipment.Chambers.Any(c => c.Definition.Id == boundary.Chamber && c.IsUsable)))
        {
            var revised = boundary with { Version = checked(boundary.Version + 1), BoundaryPausedAt = add ? view.Now : null };
            ChangeJobs(view, draft, request.Equipment, jobs with { Active = revised }, JobChangedFact);
            if (!add) ScheduleJob(draft, request.Equipment, revised, view.Now);
            return;
        }
        if (jobs.Active is { Stage: { } stage } staged &&
            (request.Chamber is null || request.Chamber == staged.Chamber) &&
            (add && !stage.IsPaused || !add && stage.IsPaused && equipment.CanAcceptWork &&
             equipment.Chambers.Any(c => c.Definition.Id == staged.Chamber && c.IsUsable)))
        {
            var revised = staged with
            {
                Version = checked(staged.Version + 1),
                Stage = add ? stage with { Remaining = TimeLeft(stage.Due, view.Now), IsPaused = true }
                            : stage with { Due = view.Now + stage.Remaining, IsPaused = false }
            };
            ChangeJobs(view, draft, request.Equipment, jobs with { Active = revised }, JobChangedFact);
            if (!add) ScheduleJob(draft, request.Equipment, revised, revised.Stage.Due);
        }
        var interruptedJob = !_productionMode && add && jobs.Active is { } active &&
            (request.Chamber is null || request.Chamber == active.Chamber) ? active : null;
        foreach (var target in equipment.Chambers)
        {
            if (request.Chamber is { } affected && target.Definition.Id != affected)
                continue;
            if (target.Work is not { } work)
                continue;
            if (interruptedJob is not null && work.OperationId == interruptedJob.Operation)
            {
                AbortChamberWork(draft, request.Equipment, target);
                continue;
            }

            if (add && !work.IsPaused)
            {
                var paused = work with
                {
                    IsPaused = true,
                    Version = checked(work.Version + 1),
                    Remaining = TimeLeft(work.Due, view.Now)
                };
                PublishChamber(draft, EquipmentFacts.WorkPaused, request.Equipment, target with
                {
                    Work = paused,
                    Processing = work.Kind == ChamberWorkKind.Process ? ChamberProcessing.Paused : ChamberProcessing.Idle,
                    Setup = work.Kind == ChamberWorkKind.Setup ? ChamberSetup.Interrupted : target.Setup
                });
            }
            else if (!add && work.IsPaused && !work.OperatorHold && equipment.CanAcceptWork && target.IsUsable)
            {
                var resumed = work with
                {
                    IsPaused = false,
                    Version = checked(work.Version + 1),
                    Due = view.Now + work.Remaining
                };
                PublishChamber(draft, EquipmentFacts.WorkResumed, request.Equipment, target with
                {
                    Work = resumed,
                    Processing = work.Kind == ChamberWorkKind.Process ? ChamberProcessing.Processing : ChamberProcessing.Idle,
                    Setup = work.Kind == ChamberWorkKind.Setup ? ChamberSetup.Changing : target.Setup
                });
                ScheduleFinish(draft, request.Equipment, target.Definition.Id, resumed);
            }
        }

        if (interruptedJob is not null)
            EndJob(view, draft, request.Equipment, jobs, jobs.ControlJobs.Single(job => job.Id == interruptedJob.ControlId),
                ControlJobStatus.Failed, request.Cause);
        if (add && request.Chamber is null)
        {
            foreach (var sample in ReadBehavior(view, request.Equipment).Samples.Where(item => item.Status == SpecialRunStatus.Running))
                Publish(draft, SamplingUpdatedFact, request.Equipment, sample with { Status = SpecialRunStatus.RecoveryRequired });
        }

        foreach (var robot in equipment.Robots)
        {
            if (robot.Transfer is not { } transfer)
                continue;
            if (request.Chamber is { } affected && !IsChamberLocation(transfer.Destination, request.Equipment, affected) &&
                !(_productionMode && jobs.Active?.Chamber == affected))
                continue;

            if (add && !transfer.IsPaused)
            {
                var paused = transfer with
                {
                    IsPaused = true,
                    CustodyUnverified = equipment.Environment is not null,
                    Version = checked(transfer.Version + 1),
                    Remaining = TimeLeft(transfer.Due, view.Now)
                };
                Publish(draft, EquipmentFacts.WaferTransferPaused, request.Equipment,
                    new RobotChanged(request.Equipment, robot with { Transfer = paused }));
            }
            else if (!add && transfer.IsPaused && equipment.CanAcceptWork &&
                DestinationChamberCanReceive(equipment, transfer.Destination) &&
                (!_productionMode || jobs.Active?.Chamber is not { } assigned ||
                 equipment.Chambers.Any(c => c.Definition.Id == assigned && c.IsUsable)))
            {
                var resumed = transfer with
                {
                    IsPaused = false,
                    CustodyUnverified = false,
                    Version = checked(transfer.Version + 1),
                    Due = view.Now + transfer.Remaining
                };
                Publish(draft, EquipmentFacts.WaferTransferResumed, request.Equipment,
                    new RobotChanged(request.Equipment, robot with { Transfer = resumed }));
                ScheduleTransferFinish(draft, request.Equipment, robot.Definition.Id, resumed, robot.Definition.TrajectorySegments);
            }
        }
    }

    private void BeginTransfer(CommandEnvelope command, TransferWafer request, IReadView view, ITransitionDraft draft,
        JobExecution? job = null, JobMaterial? scope = null)
    {
        if (!JobAllowsWork(command, request.Equipment, view, draft))
            return;
        var equipment = Read(view, request.Equipment);
        var robot = equipment?.Robots.FirstOrDefault(item => item.Definition.Id == request.Robot);
        if (equipment is null || robot is null || !equipment.CanAcceptWork || equipment.Control != EquipmentControl.Remote)
        {
            draft.Reject("The equipment or robot cannot accept a transfer.");
            return;
        }
        if (robot.Transfer is not null || request.EffectorSlot <= 0 || request.EffectorSlot > robot.Definition.EndEffectors)
        {
            draft.Reject("The robot is busy or the end effector is invalid.");
            return;
        }

        var material = _material.Read(view);
        var wafer = material.FindWafer(request.Wafer);
        if (wafer is null || request.From is null || request.To is null || request.From == request.To || wafer.Location != request.From ||
            command.ExpectedVersion is { } expected && wafer.Version != expected ||
            !CanHandleLocation(equipment, material, request.From) || !CanHandleLocation(equipment, material, request.To))
        {
            draft.Reject("The wafer source, destination, version or device accessibility is invalid.");
            return;
        }

        if (equipment.Environment is { } env &&
            (command.Type != AdvanceJobCommand || job == null || scope == null ||
             equipment.Robots.Any(r => r.Transfer != null)))
        {
            draft.Reject("Transfer permission denied by job ownership, pressure, robot zone or door interlock.");
            return;
        }
        var effector = new WaferLocation(WaferLocationKind.RobotEndEffector, request.Equipment.Value,
            request.Robot.Value, request.EffectorSlot);
        var transfer = new WaferTransfer(command.CommandId, request.Wafer, effector, request.To,
            $"equipment-wafer/{command.CommandId}", 1, checked(wafer.Version + 1),
            view.Now + robot.Definition.TransferDuration, robot.Definition.TransferDuration, false)
        {
            Source = equipment.Definition.Modules.Any(m => m.StageDuration.HasValue) ? request.From : null
        };
        if (equipment.Environment != null && TransferEvidence(equipment, material, job!, scope!, robot, transfer, true) is { } invalid)
        {
            draft.Reject(invalid);
            return;
        }
        var move = new WaferMove(request.Wafer, request.From, effector, wafer.Version);
        if (_material.BeginWaferTransfer(view, draft, move, transfer.Destination, transfer.ReservationId) is { } error)
        {
            draft.Reject(error);
            return;
        }

        if (equipment.Environment is { } idle)
            Publish(draft, LockEnvironment.Changed, request.Equipment, idle with
            {
                Door = LockEnvironment.RequiredDoor(robot.Definition.Vacuum, request.From.Kind, request.To.Kind)!.Value,
                Permit = new(transfer.OperationId, request.Robot, transfer.Wafer, request.From, request.To, transfer.ReservationId),
                Version = checked(idle.Version + 1)
            });
        Publish(draft, EquipmentFacts.WaferTransferStarted, request.Equipment,
            new RobotChanged(request.Equipment, robot with { Transfer = transfer }));
        RecordWaferObservation(view, draft, request.Equipment, move);
        ScheduleTransferFinish(draft, request.Equipment, request.Robot, transfer, robot.Definition.TrajectorySegments);
    }

    private void CompleteTransfer(FinishWaferTransfer request, IReadView view, ITransitionDraft draft)
    {
        var equipment = Read(view, request.Equipment);
        var robot = equipment?.Robots.FirstOrDefault(item => item.Definition.Id == request.Robot);
        if (equipment is null || robot?.Transfer is not { } transfer || transfer.OperationId != request.OperationId ||
            transfer.Version != request.Version || transfer.Due != view.Now || transfer.IsPaused || !equipment.CanAcceptWork)
        {
            draft.Reject("Stale or ineligible wafer transfer completion.");
            return;
        }

        var material = _material.Read(view);
        if (equipment.Environment != null && ValidateFlight(equipment, material, view, robot, transfer) is { } invalid)
        {
            draft.Reject(invalid);
            return;
        }
        if (!CanHandleLocation(equipment, material, transfer.Destination))
        {
            draft.Reject("Wafer transfer destination is no longer accessible.");
            return;
        }
        var move = new WaferMove(transfer.Wafer, transfer.Effector, transfer.Destination, transfer.WaferVersion);
        if (_material.CompleteWaferTransfer(view, draft, move, transfer.ReservationId) is { } error)
        {
            draft.Reject(error);
            return;
        }

        if (equipment.Environment is { } leased)
            Publish(draft, LockEnvironment.Changed, request.Equipment, leased with
                { Permit = null, Door = OpenDoor.Neither, Version = checked(leased.Version + 1) });
        Publish(draft, EquipmentFacts.WaferTransferCompleted, request.Equipment,
            new RobotChanged(request.Equipment, robot with { Transfer = null }, transfer));
        RecordWaferObservation(view, draft, request.Equipment, move);
        ContinueJob(view, draft, request.Equipment, transfer.OperationId, []);
    }

    private static bool CanHandleLocation(EquipmentState equipment, MaterialState material, WaferLocation position)
    {
        if (position.Slot <= 0)
            return false;
        if (position.Kind == WaferLocationKind.CarrierSlot)
        {
            var carrier = material.FindCarrier(new CarrierId(position.Owner));
            return carrier is { Location.Kind: CarrierLocationKind.LoadPort } &&
                equipment.LoadPorts.Any(port => port.Definition.Id.Value == carrier.Location.Owner &&
                    port.Recovery == PortRecovery.Clear && port.Readiness == PortTransferReadiness.Ready) &&
                position.Slot <= carrier.Capacity;
        }

        if (position.Owner != equipment.Definition.Id.Value)
            return false;
        if (position.Kind == WaferLocationKind.ChamberSlot)
        {
            var chamber = equipment.Chambers.FirstOrDefault(item => item.Definition.Id.Value == position.Position);
            return chamber is { IsUsable: true, Work: null } && position.Slot <= chamber.Definition.Capacity;
        }
        return equipment.Definition.Modules.Any(module =>
            module.Id == position.Position && module.Kind == position.Kind && position.Slot <= module.Capacity);
    }

    private static bool DestinationChamberCanReceive(EquipmentState equipment, WaferLocation destination) =>
        destination.Kind != WaferLocationKind.ChamberSlot ||
        equipment.Chambers.Any(chamber => chamber.Definition.Id.Value == destination.Position &&
            chamber.IsUsable && chamber.Work is null);

    private sealed record MotionSample(EquipmentId Equipment, RobotId Robot, string Operation, long Version, SimTime At);

    private static void ScheduleTransferFinish(ITransitionDraft draft, EquipmentId equipment, RobotId robot,
        WaferTransfer transfer, int? segments)
    {
        Schedule(draft, EquipmentCommands.CompleteTransfer, equipment,
            new FinishWaferTransfer(equipment, robot, transfer.OperationId, transfer.Version), transfer.Due);
        if (transfer.Source is null) return;
        // Bounded trajectory samples on the simulated clock, independent of the display speed.
        var duration = transfer.Remaining.Microseconds;
        var count = Math.Min(segments ?? 20, duration);
        for (long i = 1; i < count; i++)
        {
            var offset = duration / count * i + duration % count * i / count;
            var at = new SimTime(transfer.Due.Microseconds - duration + offset);
            Schedule(draft, EquipmentCommands.SampleTransfer, equipment,
                new MotionSample(equipment, robot, transfer.OperationId, transfer.Version, at), at);
        }
    }

    private static void SampleTransfer(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var sample = ReadPayload<MotionSample>(command);
        var robot = Read(view, sample.Equipment)?.Robots.SingleOrDefault(r => r.Definition.Id == sample.Robot);
        if (command.CausationId is null || sample.At != view.Now ||
            robot?.Transfer is not { IsPaused: false, Source: not null } transfer ||
            sample.Operation != transfer.OperationId || sample.Version != transfer.Version || view.Now >= transfer.Due)
            return;
        var next = transfer with { Remaining = TimeLeft(transfer.Due, view.Now) };
        Publish(draft, EquipmentFacts.TransferProgress, sample.Equipment,
            new RobotChanged(sample.Equipment, robot with { Transfer = next }));
    }

    private static SimDuration TimeLeft(SimTime due, SimTime now) =>
        new(Math.Max(0, due.Microseconds - now.Microseconds));
}
