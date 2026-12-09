using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

// Simulation-only interaction port. Physical carrier custody stays in the material ledger.
public sealed partial class EquipmentModule : IE84EquipmentEndpoint
{
    internal const string E84PortChanged = "E84PortChanged";

    public string? Stage(IReadView view, ITransitionDraft draft, E84PortUpdate update)
    {
        if (Read(view, update.Endpoint.Equipment) is not { } equipment ||
            equipment.LoadPorts.SingleOrDefault(port => port.Definition.Id == update.Endpoint.Port) is not { } port)
            return "The E84 equipment port does not exist.";

        var material = _material.Read(view);
        var location = new CarrierLocation(CarrierLocationKind.LoadPort, update.Endpoint.Port.Value, 1);
        var reservation = material.CarrierReservations.SingleOrDefault(item => item.ReservationId == update.ReservationId);
        if (reservation is null || reservation.Carrier != update.Carrier ||
            (update.Unloading ? reservation.Source : reservation.Destination) != location)
            return "The E84 request does not match a material reservation for this port.";

        var occupant = material.Carriers.SingleOrDefault(carrier => carrier.Location == location);
        bool matches = port.ReservationId == update.ReservationId && port.HandoffCarrier == update.Carrier &&
            port.HandoffUnloading == update.Unloading;
        LoadPortState updated;
        switch (update.Action)
        {
            case E84PortAction.Prepare:
                if (port.ReservationId is not null || port.Readiness != PortTransferReadiness.Ready ||
                    port.AccessMode != PortAccessMode.Automatic || !equipment.CanAcceptWork ||
                    !CanTransferCustody())
                    return "The port, device or carrier is not ready for this physical handoff.";
                updated = port with
                {
                    ReservationId = update.ReservationId, HandoffCarrier = update.Carrier,
                    HandoffUnloading = update.Unloading, Readiness = PortTransferReadiness.Busy
                };
                break;
            case E84PortAction.Transfer:
                if (!matches || port.Readiness != PortTransferReadiness.Busy || port.TransferConfirmed ||
                    !equipment.CanAcceptWork ||
                    !CanTransferCustody())
                    return "Physical transfer is out of phase or unsafe.";
                updated = port with { TransferConfirmed = true };
                break;
            case E84PortAction.Complete:
                if (!matches || port.Readiness != PortTransferReadiness.Busy || !port.TransferConfirmed ||
                    (update.Unloading ? occupant is not null : occupant?.Id != update.Carrier))
                    return "Actual port occupancy does not confirm this transfer.";
                updated = Reset(port);
                break;
            case E84PortAction.RequireRecovery:
                if (port.ReservationId is not null && !matches)
                    return "A different handoff owns the port.";
                updated = port with
                {
                    ReservationId = update.ReservationId, HandoffCarrier = update.Carrier,
                    HandoffUnloading = update.Unloading, Readiness = PortTransferReadiness.Blocked,
                    Recovery = PortRecovery.Required
                };
                break;
            case E84PortAction.Recover:
                if (!matches || port.Recovery != PortRecovery.Required)
                    return "The port has no matching handoff awaiting recovery.";
                updated = Reset(port);
                break;
            default:
                return "Unsupported E84 transition.";
        }

        Publish(draft, E84PortChanged, update.Endpoint.Equipment, updated);
        if (update.Action is E84PortAction.Complete or E84PortAction.Recover &&
            InspectCarrier(equipment, view, update.Endpoint.Port) is { } observation)
        {
            var messageId = $"e84/{update.ReservationId}/{update.Action}";
            if (reservation.Stamp is not null)
                messageId = FormattableString.Invariant($"{messageId}/{view.StateVersion + 1}");
            _reportPublisher?.StageReport(view, draft,
                new EquipmentNotification(messageId, Carrier: WithStagedVersion(observation, view) with { Handoff = CarrierHandoffStatus.Ready }));
        }
        return null;

        bool CanTransferCustody() => update.Unloading
            ? occupant?.Id == update.Carrier && SafeToUnload(equipment, material, view, update.Carrier) &&
                (!_productionMode ||
                    !CurrentVerification(view, equipment.Definition.Id, port.Definition.Id, material, update.Carrier).AccessGranted)
            : occupant is null;
    }

    private static LoadPortState Reset(LoadPortState port) => port with
    {
        ReservationId = null, HandoffCarrier = null, HandoffUnloading = false, TransferConfirmed = false,
        Readiness = PortTransferReadiness.Ready, Recovery = PortRecovery.Clear
    };

    public bool CanUnload(IReadView view, EquipmentId equipmentId, LoadPortId portId, CarrierId carrier)
    {
        if (Read(view, equipmentId) is not { } tool || ReadLoadPort(view, equipmentId, portId) is not { } observed ||
            observed.Occupant != carrier || observed.Port.AccessMode != PortAccessMode.Automatic)
            return false;
        var material = _material.Read(view);
        var verified = CurrentVerification(view, equipmentId, portId, material, carrier);
        return PortIsReady(tool, portId) && !verified.AccessGranted && SafeToUnload(tool, material, view, carrier);
    }

    private static bool SafeToUnload(EquipmentState equipment, MaterialState material, IReadView view, CarrierId carrier) =>
        !HoldsCarrier(view, equipment.Definition.Id, carrier) &&
        equipment.Chambers.All(chamber => chamber.Work is null) &&
        equipment.Robots.All(robot => robot.Transfer is null) &&
        material.Wafers.All(wafer => wafer.Location.Kind == WaferLocationKind.CarrierSlot ||
            wafer.Location.Owner != equipment.Definition.Id.Value);
}
