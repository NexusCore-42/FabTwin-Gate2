using System.Collections.Immutable;
using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using static FabTwin.Cli.Configuration.ScenarioConfiguration;

namespace FabTwin.Cli.Configuration;

public sealed record Gate3aScenarioConfiguration(Gate2ScenarioConfiguration Scenario, FleetDefinition Fleet)
{
    public static Gate3aScenarioConfiguration Load(string path) => Gate2ScenarioConfiguration.LoadFleet(path);

    public static Gate3aScenarioConfiguration Parse(string yaml) => Gate2ScenarioConfiguration.ParseFleet(yaml);
}

public sealed partial record Gate2ScenarioConfiguration
{
    private static readonly string[] FleetSections = ["vehicles", "nodes", "segments", "zones", "endpoints", "routing"];

    private static FleetDefinition ParseFleetDefinition(Dictionary<string, List<Row>> sections,
        ImmutableArray<EquipmentDefinition> equipment)
    {
        var definition = new FleetDefinition(
            [.. ReadSection(sections, "vehicles").Select(ParseVehicle)],
            [.. ReadSection(sections, "nodes").Select(ParseNode)],
            [.. ReadSection(sections, "segments").Select(ParseSegment)],
            [.. ReadSection(sections, "zones").Select(ParseZone)],
            [.. ReadSection(sections, "endpoints").Select(ParseEndpoint)]);
        var routing = ReadSection(sections, "routing");
        if (routing.Count > 1)
            throw new ScenarioConfigurationException("Only one fleet routing policy may be configured.");
        if (routing.Count == 1)
        {
            CheckFields(routing[0], "policy");
            var name = Text(routing[0], "policy");
            if (!Enum.TryParse<RoutingPolicy>(name, out var policy) || policy.ToString() != name || !Enum.IsDefined(policy))
                throw new ScenarioConfigurationException("Unknown fleet routing policy.", routing[0].Line);
            definition = definition with { Routing = policy };
        }
        if (FleetModule.Validate(definition) is { } reason)
            throw new ScenarioConfigurationException(reason);
        return definition;

        TransportEndpoint ParseEndpoint(Row row)
        {
            CheckFields(row, "kind", "owner", "slot", "node", "equipment");
            var location = CarrierPosition(row);
            var node = Text(row, "node");
            bool referencesEquipment = row.Fields.ContainsKey("equipment");
            if (location.Kind != CarrierLocationKind.LoadPort)
            {
                if (referencesEquipment)
                    throw new ScenarioConfigurationException("Only a load-port endpoint can name equipment.", row.Line);
                return new TransportEndpoint(location, node);
            }

            if (!referencesEquipment)
                throw new ScenarioConfigurationException("A load-port endpoint requires equipment.", row.Line);
            var target = new E84PortTarget(new EquipmentId(Text(row, "equipment")), new LoadPortId(location.Owner));
            if (location.Slot != 1 || !equipment.Any(tool => tool.Id == target.Equipment &&
                tool.LoadPorts.Any(port => port.Id == target.Port)))
                throw new ScenarioConfigurationException("A fleet load-port endpoint must identify a configured equipment port with slot 1.", row.Line);
            return new TransportEndpoint(location, node, target);
        }
    }

    private static FleetVehicleDefinition ParseVehicle(Row row)
    {
        CheckFields(row, "id", "initialNode", "health");
        var health = row.Fields.ContainsKey("health") ? EnumValue<FleetHealth>(row, "health") : FleetHealth.Available;
        return new FleetVehicleDefinition(Text(row, "id"), Text(row, "initialNode"), health);
    }

    private static TrackNode ParseNode(Row row)
    {
        CheckFields(row, "id", "capacity", "zone");
        var zone = row.Fields.TryGetValue("zone", out var field) ? ReadString(field) : null;
        return new TrackNode(Text(row, "id"), PositiveInt(row, "capacity"), zone);
    }

    private static TrackSegment ParseSegment(Row row)
    {
        CheckFields(row, "id", "from", "to", "travelMicroseconds", "capacity", "zone");
        var travel = ReadNonnegativeInt64(Required(row.Fields, "travelMicroseconds", row.Line), "travelMicroseconds");
        var zone = row.Fields.TryGetValue("zone", out var field) ? ReadString(field) : null;
        return new TrackSegment(Text(row, "id"), Text(row, "from"), Text(row, "to"), new SimDuration(travel),
            PositiveInt(row, "capacity"), zone);
    }

    private static ControlZone ParseZone(Row row)
    {
        CheckFields(row, "id", "capacity");
        return new ControlZone(Text(row, "id"), PositiveInt(row, "capacity"));
    }
}
