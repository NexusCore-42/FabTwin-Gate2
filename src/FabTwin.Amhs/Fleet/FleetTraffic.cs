using System.Collections.Immutable;
using FabTwin.Contracts;

namespace FabTwin.Amhs;

public sealed record TrafficBlocker(string Kind, string ResourceId, int Capacity, ImmutableArray<string> Owners);

public sealed record FleetTrafficWait(string VehicleId, string ExecutionId, string OrderId, string SegmentId,
    SimTime Since, ImmutableArray<TrafficBlocker> Blockers);

public sealed partial class FleetModule
{
    public const string SegmentEnteredFact = "FleetSegmentEntered";
    public const string SegmentExitedFact = "FleetSegmentExited";

    public static ImmutableArray<FleetTrafficWait> TrafficWaits(FleetState state)
    {
        var waits = ImmutableArray.CreateBuilder<FleetTrafficWait>();
        foreach (var candidate in TrafficCandidates(state))
        {
            var blockers = TrafficBlockers(state, candidate);
            if (!blockers.IsEmpty)
                waits.Add(new(candidate.Vehicle.Id, candidate.Execution.Id, candidate.Request.Demand.OrderId,
                    candidate.Segment.Id, candidate.Vehicle.WaitingSince, blockers));
        }
        return waits.ToImmutable();
    }

    private static CommandEnvelope? ProposeTraffic(FleetState state, IReadView view)
    {
        if (FirstAdmissibleTraffic(state) is not { } first)
            return null;

        string id = FormattableString.Invariant($"fleet-enter/{view.StateVersion}");
        return new(id, FleetCommands.Enter, 1, StateKey, "amhs-fleet", view.Now, EventPhase.Domain,
            Encode(ToStep(first)), CorrelationId: first.Request.Demand.OrderId);
    }

    private void EnterSegment(FleetState state, TrafficStep request, IReadView view, ITransitionDraft draft)
    {
        if (FirstAdmissibleTraffic(state) is not { } candidate || request != ToStep(candidate))
        {
            draft.Reject("The proposed traffic permit no longer matches vehicle, execution, or resource availability.");
            return;
        }

        var (vehicle, work, _, segment, zones) = candidate;
        var version = checked(vehicle.Version + 1);
        var token = FormattableString.Invariant($"fleet/permit/{vehicle.Id.Length}/{vehicle.Id}/{version}");
        var permit = new TrafficPermit(token, segment.Id, segment.From, segment.To, zones,
            view.Now, view.Now + segment.Duration, LoadState(view, vehicle.Id) == FleetLoad.Carrying,
            vehicle.Id, work.Demand.OrderId, work.Id, version);
        var moving = vehicle with
        {
            Node = null,
            Segment = segment.Id,
            Motion = FleetMotion.Moving,
            Version = version,
            Permit = permit
        };

        // One fact converts the origin's physical occupancy into a segment permit and destination claim.
        Publish(draft, SegmentEnteredFact, new FleetChange(moving));
        ScheduleArrival(draft, moving, work);
    }

    private static void ExitSegment(FleetState state, SegmentArrival arrival, IReadView view, ITransitionDraft draft)
    {
        var vehicle = state.Vehicles.SingleOrDefault(item => item.Id == arrival.VehicleId);
        var work = state.Executions.SingleOrDefault(item => item.Id == arrival.ExecutionId);
        if (vehicle is not { Health: FleetHealth.Available, Motion: FleetMotion.Moving, Node: null, Permit: { } permit } ||
            work is not { Phase: FleetPhase.ToSource or FleetPhase.ToDestination } ||
            vehicle.ExecutionId != work.Id || work.VehicleId != vehicle.Id ||
            vehicle.Version != arrival.VehicleVersion || work.Version != arrival.ExecutionVersion ||
            permit.Id != arrival.PermitId || permit.SegmentId != vehicle.Segment || permit.Due != view.Now)
            return;

        var arrived = vehicle with
        {
            Node = permit.To,
            Segment = null,
            Motion = FleetMotion.WaitingForTraffic,
            Version = checked(vehicle.Version + 1),
            WaitingSince = view.Now,
            Permit = null
        };
        Publish(draft, SegmentExitedFact, new FleetChange(arrived));
    }

    private static void ScheduleArrival(ITransitionDraft draft, FleetVehicle vehicle, FleetExecution work)
    {
        var permit = vehicle.Permit ?? throw new InvalidOperationException("Segment arrival requires a traffic permit.");
        var arrival = new SegmentArrival(vehicle.Id, work.Id, vehicle.Version, work.Version, permit.Id);
        var id = FormattableString.Invariant($"fleet-arrive/{permit.Id}/{vehicle.Version}/{work.Version}");
        draft.ScheduleAt(new(id, FleetCommands.Arrive, 1, StateKey, "amhs-fleet", permit.Due, EventPhase.Completion,
            Encode(arrival), CorrelationId: work.Demand.OrderId), permit.Due);
    }

    private static TrafficCandidate? FirstAdmissibleTraffic(FleetState state) =>
        TrafficCandidates(state).FirstOrDefault(candidate => TrafficBlockers(state, candidate).IsEmpty);

    internal static bool HasAdmissibleTraffic(FleetState state) => FirstAdmissibleTraffic(state) is not null;

    internal static bool CanReleaseResource(FleetState state, ScheduledCommand pending)
    {
        var command = pending.Command;
        if (command.Type == FleetCommands.Timeout)
            return false;
        if (command.Type == FleetCommands.Handoff)
        {
            var step = CanonicalJson.Deserialize<EndpointStep>(command.Payload);
            return FindWork(state, step)?.PhaseDue == command.Due;
        }
        if (command.Type != FleetCommands.Arrive)
            return true;

        var arrival = CanonicalJson.Deserialize<SegmentArrival>(command.Payload);
        return state.Vehicles.Any(item => item.Id == arrival.VehicleId && item.Version == arrival.VehicleVersion &&
                   item.ExecutionId == arrival.ExecutionId && item.Motion == FleetMotion.Moving &&
                   item.Permit?.Id == arrival.PermitId && item.Permit.Due == command.Due) &&
               state.Executions.Any(item => item.Id == arrival.ExecutionId && item.Version == arrival.ExecutionVersion);
    }

    private static IEnumerable<TrafficCandidate> TrafficCandidates(FleetState state)
    {
        var candidates = new List<TrafficCandidate>();
        foreach (var vehicle in state.Vehicles)
        {
            if (vehicle is not
                { Health: FleetHealth.Available, Motion: FleetMotion.WaitingForTraffic, Node: { } node, Permit: null } ||
                state.Executions.SingleOrDefault(item => item.Id == vehicle.ExecutionId && item.VehicleId == vehicle.Id)
                    is not { Phase: FleetPhase.ToSource or FleetPhase.ToDestination } work)
                continue;

            var location = work.Phase == FleetPhase.ToSource ? work.Demand.Source : Destination(work);
            var endpoint = Endpoint(state, location);
            if (endpoint is null)
                continue;
            var route = FleetTopology.Route(state.Definition, node, endpoint.Node);
            if (route.IsDefaultOrEmpty)
                continue;

            var request = state.Requests.Single(item => item.Demand.OrderId == work.Demand.OrderId);
            var segment = route[0];
            var zones = new[] { Node(state, segment.From).Zone, segment.Zone, Node(state, segment.To).Zone }
                .OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
            candidates.Add(new(vehicle, work, request, segment, zones));
        }

        return candidates.OrderByDescending(candidate => candidate.Request.Demand.Priority)
            .ThenBy(candidate => candidate.Vehicle.WaitingSince)
            .ThenBy(candidate => candidate.Request.Sequence)
            .ThenBy(candidate => candidate.Vehicle.Id, StringComparer.Ordinal);
    }

    private static ImmutableArray<TrafficBlocker> TrafficBlockers(FleetState state, TrafficCandidate candidate)
    {
        var blockers = ImmutableArray.CreateBuilder<TrafficBlocker>();
        var segment = candidate.Segment;
        var destination = Node(state, segment.To);
        Add("segment", segment.Id, segment.Capacity, vehicle => vehicle.Segment == segment.Id);
        Add("node", destination.Id, destination.Capacity,
            vehicle => vehicle.Node == destination.Id || vehicle.Permit?.To == destination.Id);
        foreach (var zoneId in candidate.Zones)
        {
            var zone = state.Definition.Zones.Single(item => item.Id == zoneId);
            Add("zone", zone.Id, zone.Capacity, vehicle =>
                vehicle.Permit?.Zones.Contains(zone.Id) == true ||
                vehicle.Node is { } node && Node(state, node).Zone == zone.Id);
        }
        return blockers.ToImmutable();

        void Add(string kind, string id, int capacity, Func<FleetVehicle, bool> occupies)
        {
            var owners = state.Vehicles.Where(vehicle => vehicle.Id != candidate.Vehicle.Id && occupies(vehicle))
                .Select(vehicle => vehicle.Id).Order(StringComparer.Ordinal).ToImmutableArray();
            if (owners.Length >= capacity)
                blockers.Add(new(kind, id, capacity, owners));
        }
    }

    private static TrackNode Node(FleetState state, string id) => state.Definition.Nodes.Single(node => node.Id == id);

    private static TrafficStep ToStep(TrafficCandidate candidate) =>
        new(candidate.Vehicle.Id, candidate.Execution.Id, candidate.Vehicle.Version, candidate.Execution.Version, candidate.Segment.Id);

    private sealed record TrafficStep(string VehicleId, string ExecutionId, long VehicleVersion, long ExecutionVersion, string SegmentId);
    private sealed record SegmentArrival(string VehicleId, string ExecutionId, long VehicleVersion, long ExecutionVersion, string PermitId);
    private sealed record TrafficCandidate(FleetVehicle Vehicle, FleetExecution Execution, FleetRequest Request, TrackSegment Segment,
        ImmutableArray<string> Zones);
}
