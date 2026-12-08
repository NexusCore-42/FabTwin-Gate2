using FabTwin.Contracts.Gate2;

namespace FabTwin.Contracts.Logistics;

public sealed record TransportDemand(string OrderId, CarrierId Carrier, CarrierLocation Source, CarrierLocation Destination,
    int Priority, SimDuration Timeout, SimDuration PickupDelay, SimDuration DockDelay, SimDuration CompletionDelay);

public interface IFleetMaterialPort : IMaterialCarrierTransitions
{
    string? CheckCarrierReservation(IReadView view, CarrierReservation reservation);
    string? RetargetCarrier(IReadView view, ITransitionDraft draft, RetargetCarrierReservation retarget);
}

public sealed record CustodyReservationStamp(string OrderId, string ExecutionId, long Version, SimTime AcquiredAt);

public sealed record RetargetCarrierReservation(string CurrentReservationId, long ExpectedReservationVersion,
    long ExpectedCarrierVersion, CarrierLocation ConfirmedLocation, CarrierReservation Replacement);

public enum TransportPhase
{
    WaitingForResources, Assigned, PickingUp, InTransit, Delivering, Completed, Cancelled, Failed, RecoveryRequired, CancelRequested
}

public sealed record TransportProgress(string OrderId, string? ExecutionId, string? ReservationId, TransportPhase Phase,
    long ExecutionVersion, CarrierLocation Destination, bool CustodyConfirmed, string? Reason = null);

public interface ITransportExecutionPort
{
    string? RequestTransport(TransportDemand demand, IReadView view, ITransitionDraft draft);
    TransportProgress? ReadProgress(IReadView view, string orderId);
}

public enum TransportInterventionKind { Cancel, Redirect, Reassign }

public sealed record TransportIntervention(string OrderId, string? ExecutionId, long ExecutionVersion,
    TransportInterventionKind Kind, string? Reason = null, CarrierLocation? Destination = null);

public interface ITransportRecoveryPort : ITransportExecutionPort
{
    string? Intervene(TransportIntervention intervention, IReadView view, ITransitionDraft draft);
}
