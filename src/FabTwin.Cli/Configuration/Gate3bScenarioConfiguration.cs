using System.Collections.Immutable;
using FabTwin.Amhs;
using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using static FabTwin.Cli.Configuration.ScenarioConfiguration;

namespace FabTwin.Cli.Configuration;

public sealed record Gate3bScenarioConfiguration(Gate3aScenarioConfiguration Logistics, ConfigureMes Mes,
    ImmutableArray<LotDefinition> Lots)
{
    public static Gate3bScenarioConfiguration Load(string path) => Gate2ScenarioConfiguration.LoadProduction(path);

    public static Gate3bScenarioConfiguration Parse(string text) => Gate2ScenarioConfiguration.ParseProduction(text);
}

public sealed partial record Gate2ScenarioConfiguration
{
    private static readonly string[] ProductionSections = ["routes", "tools", "lots", "production"];

    internal static Gate3bScenarioConfiguration LoadProduction(string path) =>
        LoadDocument(path, Layout.Production).Production!;

    internal static Gate3bScenarioConfiguration ParseProduction(string text) =>
        ParseDocument(text, null, Layout.Production).Production!;

    private static Gate3bScenarioConfiguration ParseProductionDefinition(Dictionary<string, List<Row>> sections,
        Gate2ScenarioConfiguration common, FleetDefinition fleet)
    {
        var routes = ReadSection(sections, "routes").Select(ParseRoute)
            .OrderBy(route => route.Id, StringComparer.Ordinal).ThenBy(route => route.Revision).ToImmutableArray();
        var tools = ReadSection(sections, "tools").Select(ParseBinding)
            .OrderBy(tool => tool.Group, StringComparer.Ordinal).ThenBy(tool => tool.Equipment.Value, StringComparer.Ordinal)
            .ThenBy(tool => tool.Port.Value, StringComparer.Ordinal).ToImmutableArray();
        foreach (var binding in tools)
        {
            var endpoint = new CarrierLocation(CarrierLocationKind.LoadPort, binding.Port.Value, 1);
            if (!fleet.Endpoints.Any(item => item.Location == endpoint &&
                item.Port == new E84PortTarget(binding.Equipment, binding.Port)))
                throw new ScenarioConfigurationException($"MES tool '{binding.Equipment.Value}' lacks its configured E84 endpoint.");
        }

        var timing = ReadSection(sections, "production");
        if (timing.Count != 1)
            throw new ScenarioConfigurationException("Gate 3B requires one production transport timing row.");
        var config = new ConfigureMes(routes, tools, ParseTransportSettings(timing[0]));
        if (MesModule.Validate(config) is { } error)
            throw new ScenarioConfigurationException(error);

        var lots = ReadSection(sections, "lots").Select(ParseLot)
            .OrderBy(lot => lot.Id, StringComparer.Ordinal).ToImmutableArray();
        if (lots.IsEmpty)
            throw new ScenarioConfigurationException("Gate 3B requires at least one lot.");
        EnsureUnique(lots.Select(lot => lot.Id), "lot");
        EnsureUnique(lots.Select(lot => lot.Carrier.Value), "lot carrier");
        foreach (var lot in lots)
        {
            if (!routes.Any(route => route.Id == lot.RouteId && route.Revision == lot.RouteRevision &&
                    route.Products.Contains(lot.Product, StringComparer.Ordinal)) ||
                !common.Material.Carriers.Any(carrier => carrier.Id == lot.Carrier))
                throw new ScenarioConfigurationException($"Lot '{lot.Id}' must identify a seeded carrier and qualified product route.");
        }

        var normalized = common with
        {
            Equipment = [.. common.Equipment.OrderBy(tool => tool.Id.Value, StringComparer.Ordinal)],
            RecipeCatalog = common.RecipeCatalog is { } recipes ? [.. recipes.Order(StringComparer.Ordinal)] : null,
            Material = common.Material with
            {
                Carriers = [.. common.Material.Carriers.OrderBy(carrier => carrier.Id.Value, StringComparer.Ordinal)],
                Wafers = [.. common.Material.Wafers.OrderBy(wafer => wafer.Id.Value, StringComparer.Ordinal)],
                EquipmentPositions = [.. common.Material.EquipmentPositions.OrderBy(slot => slot.Kind)
                    .ThenBy(slot => slot.Owner, StringComparer.Ordinal).ThenBy(slot => slot.Position, StringComparer.Ordinal)
                    .ThenBy(slot => slot.Slot)],
                CarrierPositions = [.. common.Material.CarrierPositions.OrderBy(slot => slot.Kind)
                    .ThenBy(slot => slot.Owner, StringComparer.Ordinal).ThenBy(slot => slot.Slot)]
            }
        };
        var topology = fleet with
        {
            Vehicles = [.. fleet.Vehicles.OrderBy(vehicle => vehicle.Id, StringComparer.Ordinal)],
            Nodes = [.. fleet.Nodes.OrderBy(node => node.Id, StringComparer.Ordinal)],
            Segments = [.. fleet.Segments.OrderBy(segment => segment.Id, StringComparer.Ordinal)],
            Zones = [.. fleet.Zones.OrderBy(zone => zone.Id, StringComparer.Ordinal)],
            Endpoints = [.. fleet.Endpoints.OrderBy(endpoint => endpoint.Location.Kind)
                .ThenBy(endpoint => endpoint.Location.Owner, StringComparer.Ordinal).ThenBy(endpoint => endpoint.Location.Slot)]
        };
        return new Gate3bScenarioConfiguration(new Gate3aScenarioConfiguration(normalized, topology), config, lots);
    }

    private static RouteDefinition ParseRoute(Row row)
    {
        CheckFields(row, "id", "revision", "products", "operations");
        var products = Flow<ImmutableArray<string>>(row, "products");
        return new RouteDefinition(Text(row, "id"), PositiveInt(row, "revision"),
            [.. products.Order(StringComparer.Ordinal)], Flow<ImmutableArray<OperationDefinition>>(row, "operations"));
    }

    private static ProductionTool ParseBinding(Row row)
    {
        CheckFields(row, "group", "equipment", "port");
        return new ProductionTool(Text(row, "group"), new EquipmentId(Text(row, "equipment")), new LoadPortId(Text(row, "port")));
    }

    private static LotDefinition ParseLot(Row row)
    {
        CheckFields(row, "id", "product", "route", "revision", "priority", "releaseMicroseconds", "dueMicroseconds", "carrier", "wafers", "expectedSlots");
        var priority = ReadNonnegativeInt64(Required(row.Fields, "priority", row.Line), "priority");
        if (priority > int.MaxValue)
            throw new ScenarioConfigurationException("A lot priority must fit in 32 bits.", row.Line);
        var release = ReadNonnegativeInt64(Required(row.Fields, "releaseMicroseconds", row.Line), "releaseMicroseconds");
        var due = row.Fields.TryGetValue("dueMicroseconds", out var field)
            ? new SimTime(ReadNonnegativeInt64(field, "dueMicroseconds")) : (SimTime?)null;
        var wafers = Flow<ImmutableArray<string>>(row, "wafers");
        EnsureUnique(wafers, "lot wafer");
        ImmutableArray<SlotMapEntry>? assignments = null;
        if (row.Fields.ContainsKey("expectedSlots"))
        {
            var slots = Flow<ImmutableArray<int>>(row, "expectedSlots");
            if (slots.IsDefaultOrEmpty || slots.Length != wafers.Length || slots.Any(slot => slot < 1) ||
                slots.Distinct().Count() != slots.Length)
                throw new ScenarioConfigurationException("Expected one unique positive slot per wafer.", row.Line);
            assignments = [.. wafers.Select((id, index) => new SlotMapEntry(slots[index], new WaferId(id))).OrderBy(item => item.Slot)];
        }
        return new LotDefinition(Text(row, "id"), Text(row, "product"), Text(row, "route"), PositiveInt(row, "revision"),
            (int)priority, new SimTime(release), new CarrierId(Text(row, "carrier")),
            [.. wafers.Order(StringComparer.Ordinal).Select(wafer => new WaferId(wafer))], due) { ExpectedSlots = assignments };
    }

    private static ProductionTransportSettings ParseTransportSettings(Row row)
    {
        CheckFields(row, "timeoutMicroseconds", "pickupMicroseconds", "dockMicroseconds", "completionMicroseconds");
        SimDuration Duration(string key) => new(ReadNonnegativeInt64(Required(row.Fields, key, row.Line), key));
        return new ProductionTransportSettings(Duration("timeoutMicroseconds"), Duration("pickupMicroseconds"),
            Duration("dockMicroseconds"), Duration("completionMicroseconds"));
    }
}
