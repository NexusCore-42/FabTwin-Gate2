using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed partial class EquipmentModule : IEquipmentCommunicationEndpoint
{
    internal const string CarrierVerifiedFact = "DeviceCarrierVerificationChanged";
    internal const string WaferObservedFact = "DeviceWaferLocationObserved";

    public EquipmentResponse Exchange(EquipmentRequest request, IReadView view, ITransitionDraft draft)
    {
        var equipment = Read(view, request.Equipment);
        if (equipment is null)
            return new(request.RequestId, false, "Unknown equipment.");
        try
        {
            return request.Service switch
            {
                EquipmentServices.ReadCarrier => ReportCarrier(request, equipment, view,
                    CanonicalJson.Deserialize<CarrierPortQuery>(request.Payload).Port),
                EquipmentServices.VerifyCarrier => VerifyId(request, equipment, view, draft,
                    CanonicalJson.Deserialize<VerifyCarrierId>(request.Payload)),
                EquipmentServices.VerifySlots => VerifySlots(request, equipment, view, draft,
                    CanonicalJson.Deserialize<VerifySlotMap>(request.Payload)),
                EquipmentServices.CarrierAccess => ChangeCarrierAccess(request, equipment, view, draft,
                    CanonicalJson.Deserialize<SetCarrierAccess>(request.Payload)),
                EquipmentServices.PortMode => ChangePortMode(request, equipment, view, draft,
                    CanonicalJson.Deserialize<SetPortAccessMode>(request.Payload)),
                EquipmentServices.LocateWafer => LocateWafer(request, equipment, view,
                    CanonicalJson.Deserialize<WaferLocationQuery>(request.Payload)),
                _ => ExchangeJob(request, equipment, view, draft)
            };
        }
        catch (JsonException exception)
        {
            return new(request.RequestId, false, $"Invalid equipment request: {exception.Message}");
        }
    }

    private EquipmentResponse ExchangeJob(EquipmentRequest request, EquipmentState equipment,
        IReadView view, ITransitionDraft draft) =>
        TryExchangeJob(request, equipment, view, draft) ??
        new(request.RequestId, false, "Unsupported equipment service.");

    private EquipmentResponse ReportCarrier(EquipmentRequest request, EquipmentState equipment, IReadView view, LoadPortId port)
    {
        var record = InspectCarrier(equipment, view, port);
        return record is null ? new(request.RequestId, false, "Unknown load port.")
            : CarrierResult(request, record, true);
    }

    private EquipmentResponse VerifyId(EquipmentRequest request, EquipmentState equipment, IReadView view,
        ITransitionDraft draft, VerifyCarrierId expected)
    {
        if (InspectCarrier(equipment, view, expected.Port) is not { Carrier: not null } status ||
            !PortIsReady(equipment, expected.Port))
            return new(request.RequestId, false, "No carrier is ready for identification.");
        var sensor = request.ReaderFault switch
        {
            ReaderDisturbance.Failed => new PortSensor(ReaderQuality.Failed),
            ReaderDisturbance.Unknown => new PortSensor(ReaderQuality.Unknown),
            _ => equipment.LoadPorts.Single(item => item.Definition.Id == expected.Port).Definition.Sensor
        };
        var confirmed = request.ReaderFault != ReaderDisturbance.IdMismatch && status.Carrier == expected.Expected &&
            (sensor?.ReportedId is null || sensor.ReportedId == expected.Expected.Value) &&
            (sensor is null || sensor.Quality == ReaderQuality.Good);
        var verification = CurrentVerification(view, equipment.Definition.Id, expected.Port, _material.Read(view), status.Carrier);
        verification = verification with { CarrierVerified = confirmed, SlotMapVerified = false, AccessGranted = false };
        SaveVerification(draft, verification);
        return CarrierResult(request, WithStagedVersion(status, view) with
            { CarrierVerified = confirmed, SlotMapVerified = false, AccessGranted = false },
            confirmed, confirmed ? null : sensor is { Quality: not ReaderQuality.Good }
                ? $"Carrier reader quality: {sensor.Quality}." : "Carrier ID mismatch.");
    }

    private EquipmentResponse VerifySlots(EquipmentRequest request, EquipmentState equipment, IReadView view,
        ITransitionDraft draft, VerifySlotMap expected)
    {
        if (InspectCarrier(equipment, view, expected.Port) is not { CarrierVerified: true, Carrier: not null, SlotMap: not null } status ||
            !PortIsReady(equipment, expected.Port))
            return new(request.RequestId, false, "Carrier identity must be verified before the slot map.", statusOrNull());
        var sensor = equipment.LoadPorts.Single(item => item.Definition.Id == expected.Port).Definition.Sensor;
        var observed = sensor?.ReportedSlots ?? [.. status.SlotMap.Occupied.Select(item => item.Slot)];
        bool match = request.ReaderFault != ReaderDisturbance.SlotMismatch && !expected.ExpectedOccupied.IsDefault && !observed.IsDefault &&
            observed.Distinct().Count() == observed.Length && observed.All(slot => slot > 0 && slot <= status.SlotMap.Capacity) &&
            observed.Order().SequenceEqual(expected.ExpectedOccupied.Order());
        var identityMismatch = sensor?.IdentifyWafers == true && expected.ExpectedIdentities is { } identities &&
            !status.SlotMap.Occupied.SequenceEqual(identities.OrderBy(item => item.Slot));
        match &= !identityMismatch;
        var verification = CurrentVerification(view, equipment.Definition.Id, expected.Port, _material.Read(view), status.Carrier);
        SaveVerification(draft, verification with { SlotMapVerified = match, AccessGranted = false,
            ObservedSlots = observed, ExpectedSlots = expected.ExpectedOccupied.IsDefault ? null : expected.ExpectedOccupied });
        return CarrierResult(request, WithStagedVersion(status, view) with { SlotMapVerified = match, AccessGranted = false },
            match, match ? null : identityMismatch ? "Wafer identity mismatch." : "Slot map mismatch.");

        EquipmentNotification? statusOrNull() => InspectCarrier(equipment, view, expected.Port) is { } prior
            ? new EquipmentNotification(request.RequestId, Carrier: prior) : null;
    }

    private EquipmentResponse ChangeCarrierAccess(EquipmentRequest request, EquipmentState equipment, IReadView view,
        ITransitionDraft draft, SetCarrierAccess requested)
    {
        if (InspectCarrier(equipment, view, requested.Port) is not { Carrier: not null } status ||
            !PortIsReady(equipment, requested.Port) ||
            requested.Granted && (!status.CarrierVerified || !status.SlotMapVerified))
            return new(request.RequestId, false, "Carrier access requires a ready port and successful verification.");
        var verification = CurrentVerification(view, equipment.Definition.Id, requested.Port, _material.Read(view), status.Carrier);
        SaveVerification(draft, verification with { AccessGranted = requested.Granted });
        return CarrierResult(request, WithStagedVersion(status, view) with { AccessGranted = requested.Granted }, true);
    }

    private EquipmentResponse ChangePortMode(EquipmentRequest request, EquipmentState equipment, IReadView view,
        ITransitionDraft draft, SetPortAccessMode mode)
    {
        if (!PortIsReady(equipment, mode.Port) || InspectCarrier(equipment, view, mode.Port) is not { } observation)
            return new(request.RequestId, false, "The port cannot change its access mode during a handoff.");
        var port = equipment.LoadPorts.Single(item => item.Definition.Id == mode.Port);
        Publish(draft, E84PortChanged, equipment.Definition.Id, port with
        {
            AccessMode = mode.Automatic ? PortAccessMode.Automatic : PortAccessMode.Manual
        });
        return CarrierResult(request, WithStagedVersion(observation, view) with { AccessAutomatic = mode.Automatic }, true);
    }

    private EquipmentResponse LocateWafer(EquipmentRequest request, EquipmentState equipment, IReadView view, WaferLocationQuery query)
    {
        var material = _material.Read(view);
        var wafer = material.FindWafer(query.Wafer);
        if (wafer is null || !ContainsWafer(equipment, material, wafer.Location))
            return new(request.RequestId, false, "The substrate is outside the device's observable positions.");

        var history = view.Get(HistoryKey(request.Equipment, wafer.Id)) is { } value
            ? CanonicalJson.Deserialize<ImmutableArray<WaferObservation>>(value) : [];
        return new(request.RequestId, true, null, new EquipmentNotification(request.RequestId,
            Wafer: new WaferObservation(request.Equipment, wafer.Id, wafer.Location, wafer.Version, view.Now),
            LocationHistory: history));
    }

    private static bool ContainsWafer(EquipmentState equipment, MaterialState material, WaferLocation location) =>
        location.Kind == WaferLocationKind.CarrierSlot
            ? material.FindCarrier(new CarrierId(location.Owner)) is { Location.Kind: CarrierLocationKind.LoadPort } carrier &&
                equipment.LoadPorts.Any(port => port.Definition.Id.Value == carrier.Location.Owner)
            : location.Owner == equipment.Definition.Id.Value;

    private CarrierObservation? InspectCarrier(EquipmentState equipment, IReadView view, LoadPortId id)
    {
        if (ReadLoadPort(view, equipment.Definition.Id, id) is not { } port)
            return null;
        var material = _material.Read(view);
        var verification = CurrentVerification(view, equipment.Definition.Id, id, material, port.Occupant);
        return new(equipment.Definition.Id, id, port.Occupant,
            port.Occupant is { } carrier ? material.ReadSlotMap(carrier) : null, verification.CarrierVerified,
            verification.SlotMapVerified, verification.AccessGranted, port.Port.AccessMode == PortAccessMode.Automatic, view.Now,
            port.Port.Recovery == PortRecovery.Required ? CarrierHandoffStatus.RecoveryRequired :
                port.Port.Readiness == PortTransferReadiness.Busy ? CarrierHandoffStatus.InProgress : CarrierHandoffStatus.Ready,
            view.StateVersion);
    }

    // The engine increments the state version once for an applied fact batch.
    private static CarrierObservation WithStagedVersion(CarrierObservation observation, IReadView view) =>
        observation with { SourceStateVersion = checked(view.StateVersion + 1) };

    private static bool PortIsReady(EquipmentState equipment, LoadPortId id) =>
        equipment.CanAcceptWork && equipment.LoadPorts.Any(item => item.Definition.Id == id &&
            item.Recovery == PortRecovery.Clear && item.Readiness == PortTransferReadiness.Ready);

    internal static CarrierVerification CurrentVerification(IReadView view, EquipmentId device, LoadPortId port,
        MaterialState material, CarrierId? carrier)
    {
        long version = carrier is { } id ? material.FindCarrier(id)?.Version ?? -1 : -1;
        if (view.Get(VerificationKey(device, port)) is { } item)
        {
            var value = CanonicalJson.Deserialize<CarrierVerification>(item);
            if (value.Carrier == carrier && value.CarrierVersion == version)
                return value;
        }
        return new(device, port, carrier, version, false, false, false);
    }

    private static EquipmentResponse CarrierResult(EquipmentRequest request, CarrierObservation observation, bool ok,
        string? reason = null) => new(request.RequestId, ok, reason, new EquipmentNotification(request.RequestId, Carrier: observation));

    private static void SaveVerification(ITransitionDraft draft, CarrierVerification verification) =>
        Publish(draft, CarrierVerifiedFact, verification.Equipment, verification);

    private void RecordWaferObservation(IReadView view, ITransitionDraft draft, EquipmentId equipment, WaferMove move)
    {
        var priorVersion = move.ExpectedVersion ?? throw new InvalidOperationException("A reported wafer move requires its validated version.");
        var observation = new WaferObservation(equipment, move.Wafer, move.To, checked(priorVersion + 1), view.Now);
        Publish(draft, WaferObservedFact, equipment, observation);
        var messageId = FormattableString.Invariant($"{HistoryKey(equipment, move.Wafer)}/{observation.Version}");
        _reportPublisher?.StageReport(view, draft, new EquipmentNotification(messageId,
            Wafer: observation, LocationHistory: [observation]));
    }

    internal static string VerificationKey(EquipmentId equipment, LoadPortId port) =>
        FormattableString.Invariant($"device-verification/{equipment.Value.Length}/{equipment.Value}/{port.Value}");
    internal static string HistoryKey(EquipmentId equipment, WaferId wafer) =>
        FormattableString.Invariant($"device-wafer/{equipment.Value.Length}/{equipment.Value}/{wafer.Value}");

    internal sealed record CarrierVerification(EquipmentId Equipment, LoadPortId Port, CarrierId? Carrier,
        long CarrierVersion, bool CarrierVerified, bool SlotMapVerified, bool AccessGranted)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public ImmutableArray<int>? ObservedSlots { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public ImmutableArray<int>? ExpectedSlots { get; init; }
    }

}
