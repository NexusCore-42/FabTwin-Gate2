using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Amhs;

public sealed record FleetWaitCycle(ImmutableArray<string> Vehicles, bool Closed, ImmutableArray<string> Orders);
public sealed record FleetWaitReport(ImmutableArray<FleetTrafficWait> Traffic, ImmutableArray<FleetStorageWait> Storage,
    ImmutableArray<string> WaitingOrders, ImmutableArray<FleetWaitCycle> Cycles, bool HasClosedCycle,
    bool HasReleaseScheduled, bool WaitingForExternalInput)
{
    public ImmutableArray<ResourceDelay> Delays { get; init; } = [];
}

public sealed record ResourceDelay(string OrderId, string Resource, ImmutableArray<string> Owners, string Reason,
    SimTime LastProgress, long WaitingMicroseconds, long? ExpectedReleaseMicroseconds, bool StarvationWarning);

public static class FleetReadiness
{
    public static FleetWaitReport Analyze(FleetState state, MaterialState material, IReadOnlyCollection<ScheduledCommand> future,
        SimTime? now = null, long starvationMicroseconds = 1000)
    {
        var traffic = FleetModule.TrafficWaits(state);
        var storage = FleetModule.StorageWaits(state, material);
        var waitingOrders = state.Requests.Where(request => request.ExecutionId is null && !request.Cancelled)
            .Select(request => request.Demand.OrderId).Order(StringComparer.Ordinal).ToImmutableArray();
        var blockers = traffic.ToDictionary(wait => wait.VehicleId, StringComparer.Ordinal);
        var adjacency = blockers.ToDictionary(item => item.Key, item => item.Value.Blockers.SelectMany(blocker => blocker.Owners)
            .Where(blockers.ContainsKey).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var cycles = ImmutableArray.CreateBuilder<FleetWaitCycle>();
        foreach (var members in FindCycles(adjacency))
        {
            bool closed = members.All(member => blockers[member].Blockers.Any(blocker =>
                blocker.Owners.Length >= blocker.Capacity && blocker.Owners.All(members.Contains)));
            cycles.Add(new(members, closed, [.. members.Select(member => blockers[member].OrderId)]));
        }

        var slotWaits = storage.Where(wait => wait.Reason is "destination-occupied" or "destination-reserved")
            .ToDictionary(wait => wait.OrderId, StringComparer.Ordinal);
        var slotAdjacency = slotWaits.ToDictionary(item => item.Key, item => item.Value.BlockingOrders
            .Where(slotWaits.ContainsKey).ToArray(), StringComparer.Ordinal);
        foreach (var members in FindCycles(slotAdjacency))
        {
            bool closed = members.All(member => slotWaits[member].BlockingOrders.All(members.Contains));
            cycles.Add(new([], closed, members));
        }

        var pending = future.Select(command => (Time: command.Key.Time.Microseconds,
            Release: FleetModule.FindPendingRelease(state, material, command))).Where(item => item.Release != null).ToArray();
        var releases = pending.Select(item => item.Release!).ToArray();
        bool releaseScheduled = releases.Length > 0 && (traffic.IsEmpty && storage.IsEmpty ||
            traffic.Any(wait => wait.Blockers.Any(blocker => releases.Any(release => release.Frees(blocker)))) ||
            storage.Any(wait => releases.Any(release => release.Slot == wait.Slot)));
        bool closedCycle = cycles.Any(cycle => cycle.Closed && !releases.Any(release =>
            cycle.Vehicles.Any(vehicle => blockers[vehicle].Blockers.Any(release.Frees)) ||
            cycle.Vehicles.IsEmpty && cycle.Orders.Any(order => release.Slot == slotWaits[order].Slot)));
        bool externalInput = !closedCycle && !releaseScheduled && (storage.Any(item => item.Reason is "source-unavailable" or "destination-unavailable") ||
            !waitingOrders.IsEmpty && state.Vehicles.All(vehicle => vehicle.Health != FleetHealth.Available));
        var delays = ImmutableArray.CreateBuilder<ResourceDelay>();
        if (now is { } instant)
        {
            foreach (var wait in traffic)
                foreach (var blocker in wait.Blockers)
                    Add(wait.OrderId, blocker.ResourceId, blocker.Owners, blocker.Kind, wait.Since, release => release.Frees(blocker));
            foreach (var wait in storage)
                Add(wait.OrderId, $"{wait.Slot.Owner}/{wait.Slot.Slot}",
                    [.. wait.Occupants.Select(item => item.Value), .. wait.BlockingOrders],
                    wait.Reason, wait.Since, release => release.Slot == wait.Slot);

            void Add(string orderId, string resource, ImmutableArray<string> owners, string reason, SimTime since,
                Func<FleetModule.PendingRelease, bool> frees)
            {
                var duration = instant.Microseconds - since.Microseconds;
                var due = pending.Where(item => frees(item.Release!)).Min(item => (long?)item.Time);
                delays.Add(new(orderId, resource, owners, reason, since, duration, due, duration >= starvationMicroseconds));
            }
        }
        return new(traffic, storage, waitingOrders, cycles.ToImmutable(), closedCycle, releaseScheduled, externalInput)
            { Delays = delays.ToImmutable() };
    }

    private static IEnumerable<ImmutableArray<string>> FindCycles(Dictionary<string, string[]> adjacency)
    {
        var reachable = adjacency.Keys.ToDictionary(node => node, node => Reachable(node, adjacency), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in adjacency.Keys.Order(StringComparer.Ordinal))
        {
            if (seen.Contains(node) || !reachable[node].Contains(node))
                continue;
            var members = reachable[node].Where(other => reachable[other].Contains(node)).Order(StringComparer.Ordinal).ToImmutableArray();
            seen.UnionWith(members);
            yield return members;
        }
    }

    private static HashSet<string> Reachable(string start, Dictionary<string, string[]> adjacency)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(adjacency[start]);
        while (pending.TryPop(out var next))
            if (reached.Add(next))
                foreach (var other in adjacency[next])
                    pending.Push(other);
        return reached;
    }

    public static ImmutableArray<string> Check(FleetState fleet, MaterialState material, MaterialState initialMaterial)
    {
        var problems = ImmutableArray.CreateBuilder<string>();
        if (!initialMaterial.Carriers.Select(item => item.Id).ToHashSet().SetEquals(material.Carriers.Select(item => item.Id)) ||
            material.Carriers.Select(item => item.Id).Distinct().Count() != material.Carriers.Length ||
            material.Carriers.Select(item => item.Location).Distinct().Count() != material.Carriers.Length ||
            material.Carriers.Any(item => !material.CarrierPositions.Contains(item.Location)))
            problems.Add("Carrier identity, exclusive custody or legal location is inconsistent.");
        if (!initialMaterial.Wafers.Select(item => item.Id).ToHashSet().SetEquals(material.Wafers.Select(item => item.Id)) ||
            material.Wafers.Select(item => item.Id).Distinct().Count() != material.Wafers.Length ||
            material.Wafers.Select(item => item.Location).Distinct().Count() != material.Wafers.Length ||
            material.Wafers.Any(wafer => wafer.Location.Kind == WaferLocationKind.CarrierSlot
                ? wafer.Location.Position != "" || wafer.Location.Slot <= 0 ||
                    material.FindCarrier(new(wafer.Location.Owner)) is not { } carrier || wafer.Location.Slot > carrier.Capacity
                : !material.EquipmentPositions.Contains(wafer.Location)))
            problems.Add("Wafer identity, ownership or unique slot is inconsistent.");

        if (fleet.Vehicles.Length != fleet.Definition.Vehicles.Length ||
            !fleet.Definition.Vehicles.Select(item => item.Id).ToHashSet(StringComparer.Ordinal)
                .SetEquals(fleet.Vehicles.Select(item => item.Id)))
            problems.Add("Vehicle identity changed.");
        var permits = fleet.Vehicles.Where(vehicle => vehicle.Permit is not null).Select(vehicle => vehicle.Permit!).ToArray();
        foreach (var vehicle in fleet.Vehicles)
        {
            var onVehicle = material.Carriers.Where(carrier => carrier.Location.Kind == CarrierLocationKind.Oht &&
                carrier.Location.Owner == vehicle.Id).ToArray();
            var work = fleet.Executions.FirstOrDefault(item => item.Id == vehicle.ExecutionId);
            if ((vehicle.Node is null) == (vehicle.Segment is null) ||
                vehicle.Node is { } node && !fleet.Definition.Nodes.Any(item => item.Id == node) ||
                vehicle.Segment is { } segment && !fleet.Definition.Segments.Any(item => item.Id == segment) ||
                (vehicle.Segment is null) != (vehicle.Permit is null))
                problems.Add($"Vehicle {vehicle.Id} does not occupy exactly one legal node or segment.");
            if (vehicle.Permit is { } permit && (permit.VehicleId != vehicle.Id || permit.ExecutionId != vehicle.ExecutionId ||
                    permit.Version > vehicle.Version || permit.SegmentId != vehicle.Segment ||
                    !fleet.Definition.Segments.Any(item => item.Id == permit.SegmentId && item.From == permit.From && item.To == permit.To) ||
                    permit.OrderId != work?.Demand.OrderId || permit.Loaded != (onVehicle.Length == 1)))
                problems.Add($"Vehicle {vehicle.Id} holds an invalid traffic permit.");
            if (onVehicle.Length > 1 || onVehicle.Any(carrier => carrier.Location.Slot != 1 || work?.Demand.Carrier != carrier.Id) ||
                vehicle.ExecutionId is not null && (work is null || work.VehicleId != vehicle.Id || FleetModule.IsTerminal(work.Phase)))
                problems.Add($"Vehicle {vehicle.Id} has inconsistent cargo or assignment.");
        }
        if (material.Carriers.Any(carrier => carrier.Location.Kind == CarrierLocationKind.Oht &&
            fleet.Vehicles.All(vehicle => vehicle.Id != carrier.Location.Owner)))
            problems.Add("Cargo names an unknown vehicle.");

        foreach (var node in fleet.Definition.Nodes)
            if (fleet.Vehicles.Count(vehicle => vehicle.Node == node.Id) + permits.Count(permit => permit.To == node.Id) > node.Capacity)
                problems.Add($"Track node {node.Id} exceeded capacity.");
        foreach (var segment in fleet.Definition.Segments)
            if (permits.Count(permit => permit.SegmentId == segment.Id) > segment.Capacity)
                problems.Add($"Track segment {segment.Id} exceeded capacity.");
        foreach (var zone in fleet.Definition.Zones)
            if (permits.Count(permit => permit.Zones.Contains(zone.Id)) +
                fleet.Vehicles.Count(vehicle => fleet.Definition.Nodes.Any(node => node.Id == vehicle.Node && node.Zone == zone.Id)) > zone.Capacity)
                problems.Add($"Control zone {zone.Id} exceeded capacity.");
        if (permits.Select(permit => permit.Id).Distinct(StringComparer.Ordinal).Count() != permits.Length)
            problems.Add("A traffic permit is held by multiple vehicles.");

        var leases = material.CarrierReservations;
        if (fleet.Requests.Select(item => item.Demand.OrderId).Distinct(StringComparer.Ordinal).Count() != fleet.Requests.Length ||
            fleet.Executions.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != fleet.Executions.Length)
            problems.Add("Order or execution identity is duplicated.");
        foreach (var execution in fleet.Executions.Where(work => !FleetModule.IsTerminal(work.Phase)))
        {
            var lease = leases.FirstOrDefault(item => item.ReservationId == execution.ReservationId);
            var carrier = material.FindCarrier(execution.Demand.Carrier);
            var request = fleet.Requests.FirstOrDefault(item => item.Demand.OrderId == execution.Demand.OrderId);
            if (lease?.Stamp is not { } stamp || stamp.ExecutionId != execution.Id || stamp.OrderId != execution.Demand.OrderId ||
                stamp.Version <= 0 || lease.Carrier != execution.Demand.Carrier || lease.Source != execution.Demand.Source ||
                lease.Vehicle != FleetModule.LoadSlot(execution.VehicleId) ||
                lease.Destination != (execution.RoutedDestination ?? execution.Demand.Destination) || carrier is null ||
                (carrier.Location != lease.Source && carrier.Location != lease.Vehicle && carrier.Location != lease.Destination) ||
                request?.ExecutionId != execution.Id || fleet.Vehicles.All(vehicle => vehicle.Id != execution.VehicleId ||
                    vehicle.ExecutionId != execution.Id))
                problems.Add($"Execution {execution.Id} has inconsistent custody, order or reservation.");
        }
        if (leases.Any(lease => fleet.Executions.All(work => FleetModule.IsTerminal(work.Phase) || work.ReservationId != lease.ReservationId)) ||
            leases.Select(item => item.ReservationId).Distinct(StringComparer.Ordinal).Count() != leases.Length ||
            leases.Select(item => item.Carrier).Distinct().Count() != leases.Length ||
            leases.Select(item => item.Destination).Distinct().Count() != leases.Length ||
            leases.Select(item => item.Vehicle).Distinct().Count() != leases.Length)
            problems.Add("An active custody reservation is orphaned or holds a resource twice.");

        return problems.ToImmutable();
    }
}
