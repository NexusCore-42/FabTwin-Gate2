using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Amhs;

public enum FleetHealth { Available, Faulted, Maintenance }
public enum FleetMotion { Idle, Moving, WaitingForTraffic, AtPickup, AtDelivery, RecoveryRequired }
public enum FleetLoad { Empty, Carrying }
public enum FleetPhase
{
    ToSource, PickingUp, SourceHandshake, ToDestination, DroppingOff, DestinationHandshake,
    RecoveryRequired, Completed, Cancelled, Failed
}

public sealed record FleetVehicleDefinition(string Id, string InitialNode, FleetHealth InitialHealth = FleetHealth.Available);
public sealed record TrackNode(string Id, int Capacity, string? Zone = null);
public sealed record TrackSegment(string Id, string From, string To, SimDuration Duration, int Capacity, string? Zone = null);
public sealed record ControlZone(string Id, int Capacity);

public sealed record FleetDefinition(ImmutableArray<FleetVehicleDefinition> Vehicles, ImmutableArray<TrackNode> Nodes,
    ImmutableArray<TrackSegment> Segments, ImmutableArray<ControlZone> Zones, ImmutableArray<TransportEndpoint> Endpoints)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public RoutingPolicy Routing { get; init; }
}

public enum RoutingPolicy { BreadthFirstV1, TravelDurationV1 }

public sealed record FleetVehicle(string Id, string? Node, string? Segment, FleetHealth Health, FleetMotion Motion,
    string? ExecutionId, long Version, SimTime WaitingSince, TrafficPermit? Permit = null);

public sealed record TrafficPermit(string Id, string SegmentId, string From, string To, ImmutableArray<string> Zones,
    SimTime EnteredAt, SimTime Due, bool Loaded, string VehicleId, string OrderId, string ExecutionId, long Version);

public sealed record FleetRequest(TransportDemand Demand, SimTime RequestedAt, long Sequence, string? ExecutionId = null,
    long Attempt = 1, string? ExcludedVehicle = null, bool Cancelled = false);
public sealed record FleetExecution(string Id, TransportDemand Demand, string VehicleId, FleetPhase Phase,
    string ReservationId, long Version, SimTime AssignedAt, E84PortTarget? Port = null, bool Unloading = false,
    SimTime? PhaseDue = null, SimTime? Deadline = null, long DeadlineAttempt = 1, SimTime? FinishedAt = null,
    FleetPhase? ResumePhase = null, string? Failure = null, CarrierLocation? RoutedDestination = null,
    bool CancellationRequested = false, SimDuration RemainingTravel = default);

public sealed record FleetState(FleetDefinition Definition, ImmutableArray<FleetVehicle> Vehicles,
    ImmutableArray<FleetRequest> Requests, ImmutableArray<FleetExecution> Executions)
{
    public ImmutableArray<CarrierLocation> UnavailableEndpoints { get; init; } = [];
}

public sealed record SetFleetHealth(string VehicleId, FleetHealth Health, long? ExpectedVersion = null);
public sealed record SetFleetEndpoint(CarrierLocation Location, bool Available);
public sealed record RecoverFleetTransport(string OrderId, CarrierLocation ConfirmedLocation, SimDuration Timeout,
    long? ExpectedExecutionVersion = null);

public static class FleetCommands
{
    public const string Configure = "fleet.configure";
    public const string Request = "fleet.request";
    public const string SetHealth = "fleet.health";
    public const string SetEndpoint = "fleet.endpoint";
    public const string Recover = "fleet.recover";
    internal const string Assign = "fleet.assign";
    internal const string Enter = "fleet.enter";
    internal const string Arrive = "fleet.arrive";
    internal const string Reach = "fleet.reach";
    internal const string Handoff = "fleet.handoff";
    internal const string Timeout = "fleet.timeout";
    internal const string CancelAtNode = "fleet.cancel-at-node";
}
