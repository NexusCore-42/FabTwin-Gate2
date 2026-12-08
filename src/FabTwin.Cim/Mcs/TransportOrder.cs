using System.Collections.Immutable;
using System.Text.Json.Serialization;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Cim.Mcs;

public enum TransportOrderStatus
{
    Requested,
    WaitingForResources,
    Accepted,
    Assigned,
    PickingUp,
    InTransit,
    Delivering,
    Completed,
    CancelRequested,
    Cancelled,
    Failed,
    RecoveryRequired
}

public sealed record TransportOrder(TransportDemand Demand, SimTime RequestedAt, string CorrelationId,
    TransportOrderStatus Status, long Version, TransportProgress? LastProgress = null,
    CarrierLocation? RedirectedDestination = null, SimTime? FinishedAt = null)
{
    public ImmutableArray<string> RetiredExecutions { get; init; } = [];

    [JsonIgnore]
    public string OrderId => Demand.OrderId;

    [JsonIgnore]
    public CarrierLocation Destination => RedirectedDestination ?? Demand.Destination;

    [JsonIgnore]
    public string? ExecutionId => LastProgress?.ExecutionId;

    [JsonIgnore]
    public string? FailureReason => LastProgress?.Reason;

    [JsonIgnore]
    public bool IsTerminal => Status is TransportOrderStatus.Completed or TransportOrderStatus.Cancelled or TransportOrderStatus.Failed;
}

public sealed record McsState(ImmutableArray<TransportOrder> Orders)
{
    public static McsState Empty { get; } = new([]);
}

public sealed record TransportInterventionRequest(string OrderId, long? ExpectedVersion = null,
    string? ExpectedExecutionId = null, string? Reason = null, CarrierLocation? Destination = null);

public static class McsCommands
{
    public const string Request = "mcs.request";
    public const string Cancel = "mcs.cancel";
    public const string Redirect = "mcs.redirect";
    public const string Reassign = "mcs.reassign";
    internal const string Observe = "mcs.observe";
}
