using FabTwin.Contracts.Gate2;

using K = FabTwin.Contracts.Gate2.WaferLocationKind;

namespace FabTwin.Equipment;

public enum Pressure { Atmosphere, Pumping, Vacuum, Venting }
// One physical selector makes simultaneous opening unrepresentable.
public enum OpenDoor { Neither, Atmospheric, Vacuum }
public sealed record TransferPermit(string Operation, RobotId Robot, WaferId Wafer,
    WaferLocation Source, WaferLocation Destination, string ReservationId);
public sealed record LockEnvironment(Pressure Pressure = Pressure.Atmosphere, OpenDoor Door = OpenDoor.Neither,
    TransferPermit? Permit = null, long Version = 0)
{
    public const string Changed = "ClusterEnvironmentChanged";

    public static OpenDoor? RequiredDoor(bool vacuum, WaferLocationKind from, WaferLocationKind to)
    {
        return (vacuum, from, to) switch
        {
            (false, K.CarrierSlot, K.BufferSlot) or (false, K.BufferSlot, K.CarrierSlot)
                or (false, K.BufferSlot, K.AlignerSlot) => OpenDoor.Neither,
            (false, K.AlignerSlot, K.LoadLockSlot) or (false, K.LoadLockSlot, K.BufferSlot) => OpenDoor.Atmospheric,
            (true, K.LoadLockSlot, K.ChamberSlot) or (true, K.ChamberSlot, K.LoadLockSlot) => OpenDoor.Vacuum,
            _ => null
        };
    }

    public bool Allows(bool vacuum, WaferLocationKind from, WaferLocationKind to) =>
        Permit is null && Door == OpenDoor.Neither && RequiredDoor(vacuum, from, to) != null &&
        Pressure == (vacuum ? Pressure.Vacuum : Pressure.Atmosphere);

    public bool Matches(RobotDefinition robot, WaferTransfer transfer) =>
        transfer.Source is { } from && transfer.Effector.Position == robot.Id.Value &&
        Permit == new TransferPermit(transfer.OperationId, robot.Id, transfer.Wafer, from,
            transfer.Destination, transfer.ReservationId) &&
        Door == RequiredDoor(robot.Vacuum, from.Kind, transfer.Destination.Kind) &&
        Pressure == (robot.Vacuum ? Pressure.Vacuum : Pressure.Atmosphere);

    // A phase is assigned before the incoming transfer. Only a committed dwell
    // (Stage != null) proves that pump/vent has actually begun.
    public bool MatchesStage(JobPhase? dwell) => dwell switch
    {
        JobPhase.PumpDown => Pressure == Pressure.Pumping && Door == OpenDoor.Neither && Permit is null,
        JobPhase.Vent => Pressure == Pressure.Venting && Door == OpenDoor.Neither && Permit is null,
        JobPhase.Align or JobPhase.BufferIn or JobPhase.BufferOut =>
            Pressure == Pressure.Atmosphere && Door == OpenDoor.Neither && Permit is null,
        null => Pressure is Pressure.Atmosphere or Pressure.Vacuum,
        _ => false
    };

    public bool CanCycleTo(Pressure next) => Permit is null && Door == OpenDoor.Neither &&
        (Pressure, next) is (Pressure.Atmosphere, Pressure.Pumping) or (Pressure.Pumping, Pressure.Vacuum)
            or (Pressure.Vacuum, Pressure.Venting) or (Pressure.Venting, Pressure.Atmosphere);

    public bool ValidSuccessor(LockEnvironment next, EquipmentState tool)
    {
        if (next.Version != Version + 1) return false;
        if (next.Pressure != Pressure)
            return CanCycleTo(next.Pressure) && next.Permit is null && next.Door == OpenDoor.Neither;
        if (Permit is not null)
            return next.Permit is null && next.Door == OpenDoor.Neither;
        if (next.Permit is not { } p || tool.Robots.SingleOrDefault(r => r.Definition.Id == p.Robot) is not { } arm)
            return false;
        return Allows(arm.Definition.Vacuum, p.Source.Kind, p.Destination.Kind) &&
            next.Door == RequiredDoor(arm.Definition.Vacuum, p.Source.Kind, p.Destination.Kind);
    }
}
