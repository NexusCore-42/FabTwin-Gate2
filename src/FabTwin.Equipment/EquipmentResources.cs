using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed partial class EquipmentModule
{
    private void ChangeFault(SetFault request, IReadView view, ITransitionDraft draft, bool add)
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

        var priorFaults = chamber?.Faults ?? equipment.Faults;
        if (priorFaults.Contains(request.Cause, StringComparer.Ordinal) == add)
        {
            draft.Reject(add ? "Fault cause is already active." : "Fault cause is not active.");
            return;
        }
        var faults = add
            ? priorFaults.Add(request.Cause).Sort(StringComparer.Ordinal)
            : priorFaults.Remove(request.Cause);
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
            var alarm = new AlarmObservation(request.Equipment, request.Chamber, request.Cause, add,
                checked(view.StateVersion + 1), view.Now);
            _reportPublisher?.StageReport(view, draft, new EquipmentNotification(
                FormattableString.Invariant($"alarm/{request.Equipment.Value}/{alarm.Version}")) { Alarm = alarm });
        }
        var jobs = ReadJobs(view, request.Equipment);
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
            else if (!add && work.IsPaused && equipment.CanAcceptWork && target.IsUsable)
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
            if (request.Chamber is { } affected && !IsChamberLocation(transfer.Destination, request.Equipment, affected))
                continue;

            if (add && !transfer.IsPaused)
            {
                var paused = transfer with
                {
                    IsPaused = true,
                    Version = checked(transfer.Version + 1),
                    Remaining = TimeLeft(transfer.Due, view.Now)
                };
                Publish(draft, EquipmentFacts.WaferTransferPaused, request.Equipment,
                    new RobotChanged(request.Equipment, robot with { Transfer = paused }));
            }
            else if (!add && transfer.IsPaused && equipment.CanAcceptWork &&
                DestinationChamberCanReceive(equipment, transfer.Destination))
            {
                var resumed = transfer with
                {
                    IsPaused = false,
                    Version = checked(transfer.Version + 1),
                    Due = view.Now + transfer.Remaining
                };
                Publish(draft, EquipmentFacts.WaferTransferResumed, request.Equipment,
                    new RobotChanged(request.Equipment, robot with { Transfer = resumed }));
                ScheduleTransferFinish(draft, request.Equipment, robot.Definition.Id, resumed);
            }
        }
    }

    private void BeginTransfer(CommandEnvelope command, TransferWafer request, IReadView view, ITransitionDraft draft)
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

        var effector = new WaferLocation(WaferLocationKind.RobotEndEffector, request.Equipment.Value,
            request.Robot.Value, request.EffectorSlot);
        var transfer = new WaferTransfer(command.CommandId, request.Wafer, effector, request.To,
            $"equipment-wafer/{command.CommandId}", 1, checked(wafer.Version + 1),
            view.Now + robot.Definition.TransferDuration, robot.Definition.TransferDuration, false);
        var move = new WaferMove(request.Wafer, request.From, effector, wafer.Version);
        if (_material.BeginWaferTransfer(view, draft, move, transfer.Destination, transfer.ReservationId) is { } error)
        {
            draft.Reject(error);
            return;
        }

        Publish(draft, EquipmentFacts.WaferTransferStarted, request.Equipment,
            new RobotChanged(request.Equipment, robot with { Transfer = transfer }));
        RecordWaferObservation(view, draft, request.Equipment, move);
        ScheduleTransferFinish(draft, request.Equipment, request.Robot, transfer);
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

    private static void ScheduleTransferFinish(ITransitionDraft draft, EquipmentId equipment, RobotId robot,
        WaferTransfer transfer) => Schedule(draft, EquipmentCommands.CompleteTransfer, equipment,
            new FinishWaferTransfer(equipment, robot, transfer.OperationId, transfer.Version), transfer.Due);

    private static SimDuration TimeLeft(SimTime due, SimTime now) =>
        new(Math.Max(0, due.Microseconds - now.Microseconds));
}
