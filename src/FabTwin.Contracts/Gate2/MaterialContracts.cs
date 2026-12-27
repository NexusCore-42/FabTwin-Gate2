using System.Collections.Immutable;
using System.Text.Json.Serialization;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Contracts.Gate2;

public readonly record struct EquipmentId(string Value);
public readonly record struct ChamberId(string Value);
public readonly record struct LoadPortId(string Value);
public readonly record struct WaferId(string Value);
public readonly record struct CarrierId(string Value);
public readonly record struct RobotId(string Value);

public enum WaferLocationKind
{
    CarrierSlot,
    RobotEndEffector,
    BufferSlot,
    LoadLockSlot,
    ChamberSlot,
    TransferModuleSlot,
    MetrologyStage,
    Quarantine,
    AlignerSlot
}

public enum CarrierLocationKind
{
    StockerSlot,
    Oht,
    LoadPort,
    BufferSlot,
    External,
    TransferInterface
}

public sealed record WaferLocation(WaferLocationKind Kind, string Owner, string Position, int Slot);
public sealed record CarrierLocation(CarrierLocationKind Kind, string Owner, int Slot);
public sealed record CarrierRecord(CarrierId Id, int Capacity, CarrierLocation Location, long Version = 0);
public sealed record WaferRecord(WaferId Id, WaferLocation Location, long Version = 0);
public sealed record SlotMapEntry(int Slot, WaferId Wafer);
public sealed record SlotMap(CarrierId Carrier, int Capacity, ImmutableArray<SlotMapEntry> Occupied);
public sealed record WaferMove(WaferId Wafer, WaferLocation From, WaferLocation To, long? ExpectedVersion = null);
public sealed record MoveWafers(ImmutableArray<WaferMove> Moves);
public sealed record WaferReservation(string Id, WaferId Wafer, WaferLocation Destination);
public sealed record CarrierReservation(string ReservationId, CarrierId Carrier, CarrierLocation Source,
    CarrierLocation Vehicle, CarrierLocation Destination,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CustodyReservationStamp? Stamp = null);

public sealed record MaterialSeed(
    ImmutableArray<CarrierRecord> Carriers,
    ImmutableArray<WaferRecord> Wafers,
    ImmutableArray<WaferLocation> EquipmentPositions,
    ImmutableArray<CarrierLocation> CarrierPositions);

public sealed record MaterialState(
    ImmutableArray<CarrierRecord> Carriers,
    ImmutableArray<WaferRecord> Wafers,
    ImmutableArray<WaferLocation> EquipmentPositions,
    ImmutableArray<CarrierLocation> CarrierPositions,
    ImmutableArray<WaferReservation> WaferReservations)
{
    public static MaterialState Empty { get; } = new([], [], [], [], []);
    public ImmutableArray<CarrierReservation> CarrierReservations { get; init; } = [];
    public ImmutableArray<string> UsedCarrierReservations { get; init; } = [];

    public CarrierRecord? FindCarrier(CarrierId id) => Carriers.FirstOrDefault(carrier => carrier.Id == id);
    public WaferRecord? FindWafer(WaferId id) => Wafers.FirstOrDefault(wafer => wafer.Id == id);

    public SlotMap? ReadSlotMap(CarrierId id)
    {
        if (FindCarrier(id) is not { } carrier)
            return null;

        return new SlotMap(id, carrier.Capacity,
            [.. Wafers.Where(wafer => wafer.Location.Kind == WaferLocationKind.CarrierSlot &&
                wafer.Location.Owner == id.Value).OrderBy(wafer => wafer.Location.Slot)
                .Select(wafer => new SlotMapEntry(wafer.Location.Slot, wafer.Id))]);
    }
}

public interface IMaterialTransitions
{
    MaterialState Read(IReadView view);
    string? MoveWafers(IReadView view, ITransitionDraft draft, IReadOnlyList<WaferMove> moves);
    string? BeginWaferTransfer(IReadView view, ITransitionDraft draft, WaferMove toEffector,
        WaferLocation destination, string reservationId);
    string? CompleteWaferTransfer(IReadView view, ITransitionDraft draft, WaferMove toDestination,
        string reservationId);
}

public interface IMaterialCarrierTransitions : IMaterialTransitions
{
    string? ReserveCarrier(IReadView view, ITransitionDraft draft, CarrierReservation reservation);
    string? MoveReservedCarrier(IReadView view, ITransitionDraft draft, string reservationId,
        CarrierId carrier, CarrierLocation from, CarrierLocation to);
    string? ReleaseCarrierReservation(IReadView view, ITransitionDraft draft, string reservationId,
        CarrierId carrier, CarrierLocation confirmedLocation);
}

public sealed record E84PortTarget(EquipmentId Equipment, LoadPortId Port);
public enum E84PortAction { Prepare, Transfer, Complete, RequireRecovery, Recover }
public sealed record E84PortUpdate(E84PortTarget Endpoint, string ReservationId, CarrierId Carrier,
    E84PortAction Action, bool Unloading);

public interface IE84EquipmentEndpoint
{
    string? Stage(IReadView view, ITransitionDraft draft, E84PortUpdate update);
}
