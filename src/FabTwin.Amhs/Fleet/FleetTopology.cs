using System.Collections.Immutable;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Amhs;

public static class FleetTopology
{
    internal static string? Validate(FleetDefinition topology)
    {
        if (!Enum.IsDefined(topology.Routing) || topology.Nodes.IsDefaultOrEmpty || topology.Segments.IsDefaultOrEmpty ||
            topology.Vehicles.IsDefaultOrEmpty || topology.Zones.IsDefault || topology.Endpoints.IsDefaultOrEmpty ||
            topology.Nodes.Any(item => item is null || item.Capacity <= 0) ||
            topology.Segments.Any(item => item is null || item.Capacity <= 0 || item.Duration.Microseconds <= 0) ||
            topology.Zones.Any(item => item is null || item.Capacity <= 0) ||
            topology.Vehicles.Any(item => item is null || !Enum.IsDefined(item.InitialHealth)) ||
            topology.Endpoints.Any(item => item is null || item.Location is null))
            return "Fleet requires vehicles, nodes, positive segments/capacities, and endpoints.";

        if (!Unique(topology.Nodes.Select(item => item.Id)) || !Unique(topology.Segments.Select(item => item.Id)) ||
            !Unique(topology.Zones.Select(item => item.Id)) || !Unique(topology.Vehicles.Select(item => item.Id)) ||
            topology.Endpoints.Select(item => item.Location).Distinct().Count() != topology.Endpoints.Length)
            return "Fleet resource and vehicle IDs and endpoint locations must be unique.";

        var nodes = topology.Nodes.ToDictionary(item => item.Id, StringComparer.Ordinal);
        if (topology.Nodes.Any(item => item.Zone is not null && topology.Zones.All(zone => zone.Id != item.Zone)) ||
            topology.Segments.Any(item => item.From == item.To || !nodes.ContainsKey(item.From ?? "") ||
                !nodes.ContainsKey(item.To ?? "") || item.Zone is not null && topology.Zones.All(zone => zone.Id != item.Zone)) ||
            topology.Zones.Any(zone => topology.Segments.All(segment => segment.Zone != zone.Id) &&
                topology.Nodes.All(node => node.Zone != zone.Id)))
            return "Track segments or control zones reference invalid resources.";
        if (topology.Vehicles.Any(item => !nodes.ContainsKey(item.InitialNode ?? "")) ||
            topology.Vehicles.GroupBy(item => item.InitialNode).Any(group => group.Count() > nodes[group.Key].Capacity))
            return "Initial vehicle positions exceed the capacity of a configured node.";
        if (topology.Vehicles.Select(item => nodes[item.InitialNode].Zone).Where(zone => zone is not null)
            .GroupBy(zone => zone).Any(group => group.Count() > topology.Zones.Single(zone => zone.Id == group.Key).Capacity))
            return "Initial vehicle positions exceed control-zone capacity.";

        if (topology.Endpoints.Any(item => !nodes.ContainsKey(item.Node ?? "") || item.Location.Slot <= 0 ||
                string.IsNullOrWhiteSpace(item.Location.Owner) || item.Location.Kind is CarrierLocationKind.Oht or CarrierLocationKind.External ||
                !Enum.IsDefined(item.Location.Kind) || (item.Location.Kind == CarrierLocationKind.LoadPort) != (item.Port is not null) ||
                item.Port is { } port && (port.Port.Value != item.Location.Owner || item.Location.Slot != 1)))
            return "Endpoints must identify valid custody slots, track nodes, and matching equipment ports.";

        long maximumTravel = 0;
        foreach (var segment in topology.Segments)
        {
            if (segment.Duration.Microseconds > long.MaxValue - maximumTravel)
                return "The total configured travel duration is out of range.";
            maximumTravel += segment.Duration.Microseconds;
        }
        foreach (var node in topology.Nodes)
        {
            var reachable = FindPredecessors(topology, node.Id);
            if (topology.Endpoints.Any(endpoint => endpoint.Node != node.Id && !reachable.ContainsKey(endpoint.Node)))
                return $"At least one transport endpoint is unreachable from '{node.Id}'.";
        }
        return null;
    }

    public static ImmutableArray<TrackSegment> Route(FleetDefinition topology, string from, string to)
    {
        if (from == to)
            return [];
        var predecessors = FindPredecessors(topology, from);
        if (!predecessors.ContainsKey(to))
            return default;

        var reversed = new List<TrackSegment>();
        for (var node = to; node != from; node = predecessors[node].From)
            reversed.Add(predecessors[node]);
        reversed.Reverse();
        return [.. reversed];
    }

    private static Dictionary<string, TrackSegment> FindPredecessors(FleetDefinition topology, string start)
    {
        var predecessors = new Dictionary<string, TrackSegment>(StringComparer.Ordinal);
        // Unit cost reproduces FIFO breadth-first discovery. Serial numbers break equal-cost ties.
        var queue = new PriorityQueue<string, (long Cost, long Sequence)>();
        var distance = new Dictionary<string, long>(StringComparer.Ordinal) { [start] = 0 };
        long serial = 0;
        queue.Enqueue(start, (0, serial));
        var segments = topology.Segments.OrderBy(segment => segment.Id, StringComparer.Ordinal).ToLookup(segment => segment.From);
        while (queue.TryDequeue(out var node, out var priority))
        {
            if (priority.Cost != distance[node]) continue;
            foreach (var segment in segments[node])
            {
                var weight = topology.Routing == RoutingPolicy.TravelDurationV1 ? segment.Duration.Microseconds : 1;
                var cost = checked(priority.Cost + weight);
                if (distance.TryGetValue(segment.To, out var known) && known <= cost)
                    continue;
                distance[segment.To] = cost;
                predecessors[segment.To] = segment;
                queue.Enqueue(segment.To, (cost, ++serial));
            }
        }
        return predecessors;
    }

    private static bool Unique(IEnumerable<string> ids)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return ids.All(id => !string.IsNullOrWhiteSpace(id) && seen.Add(id));
    }
}
