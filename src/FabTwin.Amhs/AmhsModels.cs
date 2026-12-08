using System.Collections.Immutable;
using System.Text.Json.Serialization;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Amhs;

public sealed record TransportEndpoint(CarrierLocation Location, string Node, E84PortTarget? Port = null);
public sealed record AmhsDefinition(string VehicleId, ImmutableArray<string> RingNodes, string InitialNode,
    SimDuration SegmentDuration, ImmutableArray<TransportEndpoint> Endpoints);
public sealed record RequestTransport(string TransferId, CarrierId Carrier, CarrierLocation Source,
    CarrierLocation Destination, SimDuration Timeout, SimDuration PickupDelay, SimDuration DockDelay,
    SimDuration CompletionDelay);
public sealed record RecoverTransport(
    string TransferId,
    CarrierLocation ConfirmedLocation,
    SimDuration Timeout,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CancelAtSource = false);
public sealed record AbortTransport(string TransferId, string Reason);

public enum TransferPhase
{
    AwaitingPickup,
    PickingUp,
    OnVehicleAtSource,
    Traveling,
    Docking,
    Docked,
    Completed,
    RecoveryRequired,
    Cancelled
}

public sealed record TransportExecution(RequestTransport Request, string ReservationId, long Attempt, TransferPhase Phase,
    bool PortHeld, string? Failure, TransferPhase? FailedPhase);

public sealed record AmhsState(AmhsDefinition Definition, string VehicleNode, ImmutableArray<TransportExecution> Executions)
{
    public TransportExecution? Active => Executions.SingleOrDefault(item =>
        item.Phase is not (TransferPhase.Completed or TransferPhase.Cancelled));
    public CarrierLocation Oht => new(CarrierLocationKind.Oht, Definition.VehicleId, 1);
}

public static class AmhsCommands
{
    public const string Configure = "amhs.configure";
    public const string Request = "amhs.request";
    public const string Recover = "amhs.recover";
    public const string Abort = "amhs.abort";
    internal const string Advance = "amhs.advance";
    internal const string Timeout = "amhs.timeout";
}
