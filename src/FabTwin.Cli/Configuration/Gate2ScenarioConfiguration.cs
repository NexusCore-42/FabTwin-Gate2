using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using static FabTwin.Cli.Configuration.ScenarioConfiguration;

namespace FabTwin.Cli.Configuration;

public sealed partial record Gate2ScenarioConfiguration(
    ulong Seed,
    long UntilMicroseconds,
    int MaxEventsPerTime,
    int MaxDelta,
    ImmutableArray<EquipmentDefinition> Equipment,
    MaterialSeed Material,
    ImmutableArray<CommandEnvelope> Commands,
    AmhsDefinition? Amhs = null,
    EapLink? Eap = null,
    ImmutableArray<string>? RecipeCatalog = null)
{
    private static readonly string[] Sections = ["equipment", "carrierPositions", "carriers", "wafers", "commands", "amhs", "eap", "recipes", "archetypes"];

    public static Gate2ScenarioConfiguration Load(string path) => LoadDocument(path, Layout.Equipment).Scenario;

    public static Gate2ScenarioConfiguration Parse(string yaml) => ParseDocument(yaml, null, Layout.Equipment).Scenario;

    internal static Gate3aScenarioConfiguration LoadFleet(string path)
    {
        var parsed = LoadDocument(path, Layout.Fleet);
        return new Gate3aScenarioConfiguration(parsed.Scenario, parsed.Fleet!);
    }

    internal static Gate3aScenarioConfiguration ParseFleet(string yaml)
    {
        var parsed = ParseDocument(yaml, null, Layout.Fleet);
        return new Gate3aScenarioConfiguration(parsed.Scenario, parsed.Fleet!);
    }

    private static ParsedScenario LoadDocument(string path, Layout layout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var source = Path.GetFullPath(path);
        return ParseDocument(ReadFile(source), reference => ReadFile(Path.GetFullPath(reference, Path.GetDirectoryName(source)!)), layout);

        static string ReadFile(string file) => File.ReadAllText(file, new UTF8Encoding(false, true));
    }

    private static ParsedScenario ParseDocument(string yaml, Func<string, string>? loadReference, Layout layout)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var (scalars, sections) = ReadDocument(yaml, layout);
        var schema = Required(scalars, "schemaVersion");
        string gate = LayoutName(layout);
        if (ReadNonnegativeInt64(schema, "schemaVersion") != (int)layout)
            throw new ScenarioConfigurationException(FormattableString.Invariant($"{gate} requires schemaVersion {(int)layout}."), schema.Line);
        var seed = Required(scalars, "seed");
        if (!ulong.TryParse(StripPlainComment(seed.Text), NumberStyles.None, CultureInfo.InvariantCulture, out var seedValue))
            throw new ScenarioConfigurationException("seed must be a decimal unsigned 64-bit integer.", seed.Line);

        var archetypes = ReadSection(sections, "archetypes").Concat(ReadReference("archetypesFile", "archetypes")).Select(row =>
        {
            CheckFields(row, "id", "behavior");
            return (Id: Text(row, "id"), Behavior: Flow<EquipmentBehavior>(row, "behavior"));
        }).ToArray();
        EnsureUnique(archetypes.Select(item => item.Id), "behavior profile");
        var profiles = archetypes.ToDictionary(item => item.Id, item => item.Behavior, StringComparer.Ordinal);
        var equipment = ReadSection(sections, "equipment").Concat(ReadReference("toolsFile", "equipment"))
            .Select(row => ParseEquipment(row, profiles)).ToImmutableArray();
        if (equipment.IsEmpty)
            throw new ScenarioConfigurationException($"{gate} requires at least one equipment configuration.");
        EnsureUnique(equipment.Select(item => item.Id.Value), "equipment");
        EnsureUnique(equipment.SelectMany(item => item.LoadPorts.Select(port => port.Id.Value)), "load port");
        var recipes = ReadSection(sections, "recipes").Select(row =>
        {
            if (layout == Layout.Production) CheckFields(row,"id","releases");
            else CheckFields(row, "id");
            return Text(row, "id");
        }).ToImmutableArray();
        EnsureUnique(recipes, "recipe catalog entry");
        if (!recipes.IsEmpty && equipment.SelectMany(tool => tool.RecipeIds).Any(id => !recipes.Contains(id, StringComparer.Ordinal)))
            throw new ScenarioConfigurationException("Equipment recipe capabilities must reference the declared recipe catalog.");

        var carrierPositions = ReadSection(sections, "carrierPositions").Select(ParseCarrierPosition).ToImmutableArray();
        var carriers = ReadSection(sections, "carriers").Select(ParseCarrier).ToImmutableArray();
        var wafers = ReadSection(sections, "wafers").Select(ParseWafer).ToImmutableArray();
        var commandSource = layout switch
        {
            Layout.Equipment => "gate2-scenario",
            Layout.Fleet => "gate3a-scenario",
            _ => "gate3b-scenario"
        };
        var commands = ReadSection(sections, "commands").Select(row => ParseCommand(row, commandSource)).ToImmutableArray();
        EnsureUnique(carriers.Select(item => item.Id.Value), "carrier");
        EnsureUnique(wafers.Select(item => item.Id.Value), "wafer");
        EnsureUnique(commands.Select(item => item.CommandId), "command");

        var positions = BuildEquipmentPositions(equipment);
        if (carrierPositions.Distinct().Count() != carrierPositions.Length)
            throw new ScenarioConfigurationException("Carrier positions must be unique.");

        var fleet = layout != Layout.Equipment ? ParseFleetDefinition(sections, equipment) : null;
        if (fleet is not null)
        {
            var fleetPositions = fleet.Endpoints.Select(endpoint => endpoint.Location)
                .Concat(fleet.Vehicles.Select(vehicle => new CarrierLocation(CarrierLocationKind.Oht, vehicle.Id, 1)))
                .ToHashSet();
            if (carrierPositions.Any(position => position.Kind != CarrierLocationKind.External && !fleetPositions.Contains(position)))
                throw new ScenarioConfigurationException("A fleet carrier position must be an endpoint or a configured OHT slot.");
            carrierPositions = [.. carrierPositions.Concat(fleet.Endpoints.Select(endpoint => endpoint.Location))
                .Concat(fleet.Vehicles.Select(vehicle => new CarrierLocation(CarrierLocationKind.Oht, vehicle.Id, 1))).Distinct()];
        }

        var legalCarrierPositions = carrierPositions.ToHashSet();
        if (carrierPositions.Any(position => position.Kind == CarrierLocationKind.LoadPort &&
            (position.Slot != 1 || !equipment.Any(tool => tool.LoadPorts.Any(port => port.Id.Value == position.Owner)))))
            throw new ScenarioConfigurationException("A load port carrier position must reference a configured equipment port with slot 1.");
        var amhsRows = ReadSection(sections, "amhs");
        if (amhsRows.Count > 1)
            throw new ScenarioConfigurationException("Gate 2 accepts a single AMHS ring configuration.");
        AmhsDefinition? amhs = null;
        if (amhsRows.Count == 1)
        {
            var row = amhsRows[0];
            CheckFields(row, "definition");
            amhs = Flow<AmhsDefinition>(row, "definition");
            if (AmhsModule.Validate(amhs) is { } reason)
                throw new ScenarioConfigurationException(reason, row.Line);
            if (!legalCarrierPositions.Contains(new CarrierLocation(CarrierLocationKind.Oht, amhs.VehicleId, 1)) ||
                amhs.Endpoints.Any(endpoint => !legalCarrierPositions.Contains(endpoint.Location) ||
                    endpoint.Port is { } target && !equipment.Any(tool => tool.Id == target.Equipment &&
                        tool.LoadPorts.Any(port => port.Id == target.Port))))
                throw new ScenarioConfigurationException("AMHS endpoints or vehicle slots are not declared in the scenario.");
        }
        if (fleet is null && carrierPositions.Any(position => position.Kind == CarrierLocationKind.Oht &&
            (amhs is null || position.Owner != amhs.VehicleId || position.Slot != 1)))
            throw new ScenarioConfigurationException("An OHT slot must belong to the configured vehicle at slot 1.");
        var occupiedCarrierPositions = new HashSet<CarrierLocation>();
        var carrierById = carriers.ToDictionary(item => item.Id.Value, StringComparer.Ordinal);
        foreach (var carrier in carriers)
        {
            if (!legalCarrierPositions.Contains(carrier.Location) || !occupiedCarrierPositions.Add(carrier.Location))
                throw new ScenarioConfigurationException($"Carrier '{carrier.Id.Value}' must begin in a unique configured position.");
            if (carrier.Location.Kind == CarrierLocationKind.Oht)
                throw new ScenarioConfigurationException("Vehicles must begin empty.");
        }

        var occupiedWaferPositions = new HashSet<WaferLocation>();
        var legalEquipmentPositions = positions.ToHashSet();
        foreach (var wafer in wafers)
        {
            var location = wafer.Location;
            bool valid = location.Kind == WaferLocationKind.CarrierSlot
                ? location.Position.Length == 0 && carrierById.TryGetValue(location.Owner, out var carrier)
                    && location.Slot <= carrier.Capacity
                : legalEquipmentPositions.Contains(location);
            if (!valid || !occupiedWaferPositions.Add(location))
                throw new ScenarioConfigurationException($"Wafer '{wafer.Id.Value}' must begin in a unique valid slot.");
        }

        var configuration = new Gate2ScenarioConfiguration(
            seedValue,
            ReadNonnegativeInt64(Required(scalars, "untilMicroseconds"), "untilMicroseconds"),
            ReadLimit(scalars, "maxEventsPerTime", DefaultMaxEventsPerTime, minimum: 1),
            ReadLimit(scalars, "maxDelta", DefaultMaxDelta, minimum: 0),
            equipment,
            new MaterialSeed(carriers, wafers, positions, carrierPositions),
            commands,
            amhs,
            ParseEap(ReadSection(sections, "eap")),
            recipes.IsEmpty ? null : recipes);
        return new ParsedScenario(configuration, fleet, layout == Layout.Production
            ? ParseProductionDefinition(sections, configuration, fleet!)
            : null);

        IReadOnlyList<Row> ReadReference(string field, string section)
        {
            if (!scalars.TryGetValue(field, out var value))
                return [];
            if (loadReference is null)
                throw new ScenarioConfigurationException($"A {field} reference requires a scenario file path.", value.Line);
            var (referenceScalars, referenceSections) = ReadDocument(loadReference(ReadString(value)));
            if (referenceScalars.Count != 0 || referenceSections.Count != 1 || !referenceSections.TryGetValue(section, out var rows))
                throw new ScenarioConfigurationException($"The referenced file must contain only the {section} section.", value.Line);
            return rows;
        }
    }

    private static EapLink? ParseEap(IReadOnlyList<Row> rows)
    {
        if (rows.Count == 0)
            return null;
        if (rows.Count != 1)
            throw new ScenarioConfigurationException("Gate 2 accepts a single EAP link.");
        var row = rows[0];
        CheckFields(row, "definition");
        var link = Flow<EapLink>(row, "definition");
        if (link.Timeout.Microseconds == 0)
            throw new ScenarioConfigurationException("The EAP link timeout must be positive.", row.Line);
        return link;
    }

    private static EquipmentDefinition ParseEquipment(Row row, IReadOnlyDictionary<string, EquipmentBehavior> profiles)
    {
        CheckFields(row, "id", "chambers", "loadPorts", "robots", "modules", "recipeIds", "archetype");
        EquipmentBehavior? behavior = null;
        if (row.Fields.TryGetValue("archetype", out var profile) && !profiles.TryGetValue(ReadString(profile), out behavior))
            throw new ScenarioConfigurationException("Unknown equipment archetype.", profile.Line);
        var tool = new EquipmentDefinition(
            new EquipmentId(Text(row, "id")),
            Flow<ImmutableArray<ChamberDefinition>>(row, "chambers"),
            Flow<ImmutableArray<LoadPortDefinition>>(row, "loadPorts"),
            Flow<ImmutableArray<RobotDefinition>>(row, "robots"),
            Flow<ImmutableArray<PositionModuleDefinition>>(row, "modules"),
            Flow<ImmutableArray<string>>(row, "recipeIds"),
            behavior);
        if (EquipmentModule.Validate(tool) is { } reason)
            throw new ScenarioConfigurationException(reason, row.Line);
        return tool;
    }

    private static CarrierLocation ParseCarrierPosition(Row row)
    {
        CheckFields(row, "kind", "owner", "slot");
        return CarrierPosition(row);
    }

    private static CarrierRecord ParseCarrier(Row row)
    {
        CheckFields(row, "id", "capacity", "kind", "owner", "slot");
        int capacity = PositiveInt(row, "capacity");
        if (capacity > 25)
            throw new ScenarioConfigurationException("A 300 mm FOUP cannot exceed 25 slots.", row.Line);
        return new CarrierRecord(new CarrierId(Text(row, "id")), capacity, CarrierPosition(row));
    }

    private static WaferRecord ParseWafer(Row row)
    {
        CheckFields(row, "id", "kind", "owner", "position", "slot");
        var kind = EnumValue<WaferLocationKind>(row, "kind");
        var position = row.Fields.TryGetValue("position", out var value) ? ReadString(value) : "";
        return new WaferRecord(new WaferId(Text(row, "id")),
            new WaferLocation(kind, Text(row, "owner"), position, PositiveInt(row, "slot")));
    }

    private static CommandEnvelope ParseCommand(Row row, string source)
    {
        CheckFields(row, "id", "atMicroseconds", "phase", "type", "target", "payload", "expectedVersion", "correlationId");
        var id = Text(row, "id");
        if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            throw new ScenarioConfigurationException("Command id must use ASCII letters, digits, '.', '_' or '-'.", row.Line);
        var phase = Text(row, "phase") switch
        {
            "completion" => EventPhase.Completion,
            "availability" => EventPhase.Availability,
            "domain" => EventPhase.Domain,
            _ => throw new ScenarioConfigurationException("Unknown event phase.", row.Line)
        };
        var type = Text(row, "type");
        Gate2ScenarioRunner.ValidateExternalCommand(type, source == "gate3b-scenario");
        var payload = Flow<JsonElement>(row, "payload");
        bool Valid<T>(Func<T,bool> validate)
        {
            try { return validate(CanonicalJson.Deserialize<T>(payload)); }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            { return false; }
        }
        static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);
        if (payload.ValueKind != JsonValueKind.Object || !payload.EnumerateObject().Any() || !(type switch
        {
            EapModule.Send => Valid<EquipmentRequest>(r => Present(r.RequestId) && Present(r.Equipment.Value) &&
                Present(r.Service) && r.Payload.ValueKind == JsonValueKind.Object),
            EquipmentCommands.Fault or EquipmentCommands.Recover =>
                Valid<SetFault>(r => Present(r.Equipment.Value) && Present(r.Cause)),
            EquipmentCommands.Start => Valid<StartProcessing>(r => Present(r.Equipment.Value) &&
                Present(r.Chamber.Value) && Present(r.RecipeId) && !r.Wafers.IsDefaultOrEmpty),
            EquipmentCommands.Setup => Valid<SetupChamber>(r => Present(r.Equipment.Value) &&
                Present(r.Chamber.Value) && Present(r.RecipeId)),
            AmhsCommands.Request => Valid<RequestTransport>(r => Present(r.TransferId) && Present(r.Carrier.Value)),
            _ => true
        }))
            throw new ScenarioConfigurationException($"Invalid payload for command '{id}' ({type}).", row.Line);
        return new CommandEnvelope(id, type, 1, Text(row, "target"), source,
            new SimTime(ReadNonnegativeInt64(Required(row.Fields, "atMicroseconds", row.Line), "atMicroseconds")),
            phase, payload,
            CorrelationId: row.Fields.TryGetValue("correlationId", out var correlation) ? ReadString(correlation) : null,
            ExpectedVersion: row.Fields.TryGetValue("expectedVersion", out var version)
                ? ReadNonnegativeInt64(version, "expectedVersion") : null);
    }

    private static ImmutableArray<WaferLocation> BuildEquipmentPositions(ImmutableArray<EquipmentDefinition> equipment)
    {
        var positions = ImmutableArray.CreateBuilder<WaferLocation>();
        foreach (var tool in equipment)
        {
            foreach (var chamber in tool.Chambers)
                AddPositions(tool.Id.Value, chamber.Id.Value, WaferLocationKind.ChamberSlot, chamber.Capacity);
            foreach (var robot in tool.Robots)
                AddPositions(tool.Id.Value, robot.Id.Value, WaferLocationKind.RobotEndEffector, robot.EndEffectors);
            foreach (var module in tool.Modules)
                AddPositions(tool.Id.Value, module.Id, module.Kind, module.Capacity);
        }

        if (positions.Distinct().Count() != positions.Count)
            throw new ScenarioConfigurationException("Equipment wafer positions must be unique.");
        return positions.ToImmutable();

        void AddPositions(string owner, string position, WaferLocationKind kind, int capacity)
        {
            if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(position) ||
                capacity <= 0 || capacity == int.MaxValue || kind == WaferLocationKind.CarrierSlot || !Enum.IsDefined(kind))
                throw new ScenarioConfigurationException($"Invalid wafer position module '{owner}/{position}'.");
            for (var slot = 1; slot <= capacity; slot++)
                positions.Add(new WaferLocation(kind, owner, position, slot));
        }
    }

    private static CarrierLocation CarrierPosition(Row row) =>
        new(EnumValue<CarrierLocationKind>(row, "kind"), Text(row, "owner"), PositiveInt(row, "slot"));

    private static T EnumValue<T>(Row row, string key) where T : struct, Enum
    {
        var name = Text(row, key);
        if (Enum.GetNames<T>().Contains(name, StringComparer.Ordinal))
            return Enum.Parse<T>(name);
        throw new ScenarioConfigurationException($"Unknown {key} '{name}'.", row.Line);
    }

    private static int PositiveInt(Row row, string key)
    {
        var value = ReadNonnegativeInt64(Required(row.Fields, key, row.Line), key);
        if (value is > 0 and <= int.MaxValue)
            return (int)value;
        throw new ScenarioConfigurationException($"{key} must be a positive 32-bit integer.", row.Line);
    }

    private static string Text(Row row, string key) => ReadString(Required(row.Fields, key, row.Line));

    private static T Flow<T>(Row row, string key)
    {
        var field = Required(row.Fields, key, row.Line);
        var bytes = Encoding.UTF8.GetBytes(field.Text);
        try
        {
            var reader = new Utf8JsonReader(bytes);
            using var value = JsonDocument.ParseValue(ref reader);
            var suffix = Encoding.UTF8.GetString(bytes.AsSpan(checked((int)reader.BytesConsumed)));
            if (!string.IsNullOrWhiteSpace(suffix) &&
                (!char.IsWhiteSpace(suffix[0]) || !suffix.TrimStart().StartsWith('#')))
                throw new JsonException("Unexpected characters after the flow value.");
            return CanonicalJson.Deserialize<T>(CanonicalJson.Serialize(value.RootElement));
        }
        catch (JsonException exception)
        {
            throw new ScenarioConfigurationException($"{key} requires a JSON-compatible YAML flow value.", field.Line, exception);
        }
    }

    private static void CheckFields(Row row, params string[] names)
    {
        foreach (var (name, field) in row.Fields)
            if (!names.Contains(name, StringComparer.Ordinal))
                throw new ScenarioConfigurationException($"Unknown field '{name}'.", field.Line);
    }

    private static void EnsureUnique(IEnumerable<string> ids, string kind)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
            if (string.IsNullOrWhiteSpace(id) || !known.Add(id))
                throw new ScenarioConfigurationException($"A {kind} identifier is empty or duplicated: '{id}'.");
    }

    private static List<Row> ReadSection(Dictionary<string, List<Row>> sections, string name) =>
        sections.TryGetValue(name, out var rows) ? rows : [];

    private static (Dictionary<string, Field> Scalars, Dictionary<string, List<Row>> Sections) ReadDocument(
        string yaml, Layout layout = Layout.Equipment)
    {
        var scalars = new Dictionary<string, Field>(StringComparer.Ordinal);
        var sections = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        var lines = ReadLines(yaml);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.Indent != 0)
                throw new ScenarioConfigurationException("Expected a top-level configuration field.", line.Number);
            var (key, field) = ParseField(line.Text, line.Number);
            bool legacySection = Sections.Contains(key, StringComparer.Ordinal) && (layout == Layout.Equipment || key != "amhs");
            bool fleetSection = layout != Layout.Equipment && FleetSections.Contains(key, StringComparer.Ordinal);
            bool productionSection = layout == Layout.Production && ProductionSections.Contains(key, StringComparer.Ordinal);
            if (!legacySection && !fleetSection && !productionSection)
            {
                if (key is not ("schemaVersion" or "seed" or "untilMicroseconds" or "maxEventsPerTime" or "maxDelta" or
                    "archetypesFile" or "toolsFile"))
                    throw new ScenarioConfigurationException($"Unknown {LayoutName(layout)} field '{key}'.", line.Number);
                Add(scalars, key, field);
                continue;
            }

            var rows = new List<Row>();
            if (!sections.TryAdd(key, rows))
                throw new ScenarioConfigurationException($"Duplicate section '{key}'.", line.Number);
            var content = StripPlainComment(field.Text);
            if (content == "[]")
                continue;
            if (content.Length != 0)
                throw new ScenarioConfigurationException("Expected a block sequence or [].", line.Number);

            while (index + 1 < lines.Count && lines[index + 1].Indent > 0)
            {
                var entry = lines[++index];
                if (entry.Indent != 2 || !entry.Text.StartsWith("- ", StringComparison.Ordinal))
                    throw new ScenarioConfigurationException("Expected a list item indented by two spaces.", entry.Number);
                var fields = new Dictionary<string, Field>(StringComparer.Ordinal);
                var (first, firstField) = ParseField(entry.Text[2..].TrimStart(), entry.Number);
                Add(fields, first, firstField);
                while (index + 1 < lines.Count && lines[index + 1].Indent > 2)
                {
                    var nested = lines[++index];
                    if (nested.Indent != 4)
                        throw new ScenarioConfigurationException("Expected an item field indented by four spaces.", nested.Number);
                    var (itemKey, itemField) = ParseField(nested.Text, nested.Number);
                    Add(fields, itemKey, itemField);
                }

                rows.Add(new Row(entry.Number, fields));
            }

            if (rows.Count == 0)
                throw new ScenarioConfigurationException($"Use {key}: [] for an empty list.", line.Number);
        }

        return (scalars, sections);
    }

    private sealed record Row(int Line, Dictionary<string, Field> Fields);

    private enum Layout { Equipment = 2, Fleet = 3, Production = 4 }

    private static string LayoutName(Layout layout) => layout switch
    {
        Layout.Equipment => "Gate 2",
        Layout.Fleet => "Gate 3A",
        _ => "Gate 3B"
    };

    private sealed record ParsedScenario(Gate2ScenarioConfiguration Scenario, FleetDefinition? Fleet,
        Gate3bScenarioConfiguration? Production);
}
