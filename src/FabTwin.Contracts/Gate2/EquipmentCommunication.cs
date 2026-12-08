using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FabTwin.Contracts.Gate2;

public sealed record EquipmentRequest(string RequestId, EquipmentId Equipment, string Service, JsonElement Payload);
public sealed record EquipmentResponse(string RequestId, bool Accepted, string? Reason, EquipmentNotification? Observation = null);
public enum CarrierHandoffStatus { Ready, InProgress, RecoveryRequired }
public sealed record CarrierObservation(EquipmentId Equipment, LoadPortId Port, CarrierId? Carrier, SlotMap? SlotMap,
    bool CarrierVerified, bool SlotMapVerified, bool AccessGranted, bool AccessAutomatic, SimTime ObservedAt,
    CarrierHandoffStatus Handoff = CarrierHandoffStatus.Ready,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SourceStateVersion = null);
public sealed record WaferObservation(EquipmentId Equipment, WaferId Wafer, WaferLocation Location, long Version, SimTime ObservedAt);
public sealed record EquipmentNotification(string MessageId, CarrierObservation? Carrier = null, WaferObservation? Wafer = null,
    ImmutableArray<WaferObservation>? LocationHistory = null, JobObservation? Job = null)
{
    [JsonIgnore]
    public ImmutableArray<WaferObservation> History => LocationHistory ?? [];
}

public sealed record CarrierPortQuery(LoadPortId Port);
public sealed record VerifyCarrierId(LoadPortId Port, CarrierId Expected);
public sealed record VerifySlotMap(LoadPortId Port, ImmutableArray<int> ExpectedOccupied);
public sealed record SetCarrierAccess(LoadPortId Port, bool Granted);
public sealed record SetPortAccessMode(LoadPortId Port, bool Automatic);
public sealed record WaferLocationQuery(WaferId Wafer);

public static class EquipmentServices
{
    public const string ReadCarrier = "carrier.read";
    public const string VerifyCarrier = "carrier.verify-id";
    public const string VerifySlots = "carrier.verify-slots";
    public const string CarrierAccess = "carrier.access";
    public const string PortMode = "carrier.port-mode";
    public const string LocateWafer = "substrate.locate";
    public const string CreateProcessJob = "job.process.create";
    public const string CreateControlJob = "job.control.create";
    public const string StartControlJob = "job.control.start";
    public const string AbortControlJob = "job.control.abort";
    public const string ReadControlJob = "job.control.read";
}

public interface IEquipmentCommunicationEndpoint
{
    EquipmentResponse Exchange(EquipmentRequest request, IReadView view, ITransitionDraft draft);
}

public interface IEquipmentReportPublisher
{
    void StageReport(IReadView view, ITransitionDraft draft, EquipmentNotification notification);
}
