using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;

namespace FabTwin.Cli;

/// <summary>Closed command vocabulary for the live gateway. No client-provided payload becomes a raw kernel command.</summary>
public static class LiveOperations
{
    public static Gate3bScenarioConfiguration Prepare(Gate3bScenarioConfiguration scenario)
    {
        var common = scenario.Logistics.Scenario;
        if (common.Eap is not { FirstCheck: null } link) return scenario;
        return scenario with { Logistics = scenario.Logistics with { Scenario = common with
        {
            Eap = link with { CompletionPolicy = new(new(100), new(new(25), 40, new(1200))) }
        } } };
    }

    public static Gate3bScenarioConfiguration Manual(Gate3bScenarioConfiguration scenario)
    {
        var empty = Prepare(scenario) with { Lots = [] };
        var logistics = empty.Logistics;
        var common = logistics.Scenario;
        var stock = logistics.Fleet.Endpoints.FirstOrDefault(e => e.Location.Kind == CarrierLocationKind.StockerSlot);
        if (stock == null) return empty;
        // The manual sandbox allocates one receiving bay at the configured stocker before initialization.
        var next = common.Material.CarrierPositions.Where(p => p.Kind == stock.Location.Kind && p.Owner == stock.Location.Owner)
            .Max(p => p.Slot) + 1;
        var bay = stock.Location with { Slot = next };
        return empty with { Logistics = logistics with
        {
            Fleet = logistics.Fleet with { Endpoints = logistics.Fleet.Endpoints.Add(stock with { Location = bay }) },
            Scenario = common with { UntilMicroseconds = Math.Max(16000, common.UntilMicroseconds), Material = common.Material with
            {
                CarrierPositions = common.Material.CarrierPositions.Add(bay)
            } }
        } };
    }

    // Presets inject exogenous disturbances only. Times belong to gate3b_single_lot.
    public static Gate3bScenarioConfiguration Demo(Gate3bScenarioConfiguration scenario, string id)
    {
        var active = Prepare(scenario);
        var common = active.Logistics.Scenario;
        var lot = active.Lots.Single();
        var tool = active.Mes.Tools!.Value.First();
        var eq = common.Equipment.Single(e => e.Id == tool.Equipment);
        var request = id switch
        {
            "carrier" => Input(1, EapModule.ArmFault, EapModule.StateKey,
                new LiveLinkFault("carrierMismatch", "Demonstrate a carrier read mismatch", tool.Equipment.Value)),
            "equipment" => Input(40, EquipmentCommands.Fault, tool.Equipment.Value,
                new SetFault(tool.Equipment, eq.Chambers.First().Id, "Engineering chamber interruption")),
            "loaded" => Input(11, FleetCommands.SetHealth, FleetModule.StateKey,
                new SetFleetHealth(active.Logistics.Fleet.Vehicles.First().Id, FleetHealth.Faulted)),
            "partial" => Input(52, EapModule.Send, EapModule.StateKey,
                new EquipmentRequest($"demo/{id}", tool.Equipment, EquipmentServices.AbortControlJob,
                    Encode(new ControlJobRequest("cj/" + MesModule.VisitIdentity(lot, 0, 1))))),
            _ => throw new ArgumentException("Unknown manufacturing experiment.")
        };
        return active with { Logistics = active.Logistics with { Scenario = common with { Commands = common.Commands.Add(request) } } };
        CommandEnvelope Input(long at, string type, string target, object payload) =>
            new("experiment/" + id, type, 1, target, "experiment", new(at), EventPhase.Domain, Encode(payload));
    }

    public static object Options(Gate3bScenarioConfiguration scenario, SimulationCheckpoint state)
    {
        var ledger = Read<MaterialState>(state, MaterialModule.StateKey) ?? MaterialState.Empty;
        var mes = Read<MesState>(state, MesModule.StateKey);
        var orders = Read<McsState>(state, McsModule.StateKey) ?? McsState.Empty;
        return new
        {
            routes = scenario.Mes.Routes.Where(r => Qualified(scenario, r)),
            stock = ReceivingBays(state),
            carriers = ledger.Carriers.Where(c => Available(c, ledger, mes, orders))
                .Select(c => new { id = c.Id.Value, owner = c.Location.Owner, slot = c.Location.Slot,
                    wafers = ledger.ReadSlotMap(c.Id)!.Occupied.Select(w => w.Wafer.Value) }),
            destinations = scenario.Logistics.Fleet.Endpoints.Select(e => new
                { e.Location.Owner, e.Location.Slot, kind = e.Location.Kind.ToString() })
        };
    }

    public static CommandEnvelope Build(Gate3bScenarioConfiguration scenario, SimulationCheckpoint state,
        string id, string action, JsonElement payload, string actor, string reason)
    {
        if (payload.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(actor) || actor.Length > 100)
            throw new ArgumentException("An operator and structured command data are required.");
        var equipment = new EquipmentId(Optional("equipmentId") ?? "");
        var now = state.Now;
        var trigger = Optional("trigger") ?? "immediate";
        var times = scenario.Mes.Transport ?? throw new ArgumentException("Missing transport settings.");
        switch (action)
        {
            case "process-inject":
                if (scenario.ProcessControl==null || trigger!="immediate")throw new ArgumentException("No active process profile");
                return Send(FabTwin.ProcessControl.EtchModule.Inject,FabTwin.ProcessControl.EtchState.Key,
                    new FabTwin.ProcessControl.EtchInjection(Require("kind")));
            case "withdraw-recipe":
                if (scenario.Rms == null || trigger!="immediate") throw new ArgumentException("No live RMS catalog.");
                return Send(FabTwin.ProcessControl.RecipeModule.Withdraw, RecipeState.Key,
                    new WithdrawRecipe(Require("recipeId"),checked((int)Number("revision")),Require("digest"),actor,Reason()));
            case "admit-material":
                var bay = Destination();
                if (!ReceivingBays(state).Contains(bay))
                    throw new ArgumentException("The receiving slot is occupied, reserved or unavailable.");
                var quantity = Number("quantity");
                if (quantity is < 1 or > 25)
                    throw new ArgumentException("A FOUP admits 1 to 25 wafers.");
                var incoming = NewIdentity("carrierId");
                return Send(MaterialModule.AdmitCommand, MaterialModule.StateKey,
                    new ExternalAdmission(id, actor, Reason(), new(new(incoming), 25, bay),
                        [.. Enumerable.Range(1, (int)quantity).Select(n =>
                            new WaferRecord(new(FormattableString.Invariant($"{incoming}-W{n:D2}")),
                                new(WaferLocationKind.CarrierSlot, incoming, "", n)))]));
            case "create-lot":
                var lotId = NewIdentity("lotId");
                var route = scenario.Mes.Routes.SingleOrDefault(r => r.Id == Require("routeId") &&
                    r.Revision == Number("routeRevision") && r.Products.Contains(Require("product")));
                if (route is null || !Qualified(scenario, route))
                    throw new ArgumentException("The route revision, product and qualified tools must agree.");
                var mes = Required<MesState>(MesModule.StateKey);
                var material = Required<MaterialState>(MaterialModule.StateKey);
                var carrier = material.FindCarrier(new(Require("carrierId")));
                if (carrier is null || !Available(carrier, material, mes, Read<McsState>(state, McsModule.StateKey) ?? McsState.Empty) ||
                    mes.Lots.Any(l => l.Definition.Id == lotId))
                    throw new ArgumentException("Lot ID or stocked carrier is unavailable.");
                var slots = material.ReadSlotMap(carrier.Id)!.Occupied;
                if (payload.TryGetProperty("quantity", out _) && Number("quantity") != slots.Length)
                    throw new ArgumentException("Existing material requires the complete carrier membership.");
                return Send(Flag("autoRelease") ? MesCommands.Admit : MesCommands.AdmitManual, MesModule.StateKey,
                    new LotDefinition(lotId, Require("product"), route.Id, route.Revision, Priority(), now, carrier.Id,
                        [.. slots.Select(s => s.Wafer)]) { ExpectedSlots = slots });
            case "release-lot":
            case "hold-lot":
            case "release-hold":
            case "cancel-lot":
                return Send(action switch
                {
                    "release-lot" => MesCommands.Release, "hold-lot" => MesCommands.Hold,
                    "release-hold" => MesCommands.ReleaseHold, _ => MesCommands.Cancel
                }, MesModule.StateKey, new LotAction(Require("lotId"), Number("version"), reason));
            case "authorize-recovery":
                return Send(MesCommands.Authorize, MesModule.StateKey, new Disposition(Require("caseId"),
                    Number("version"), actor, Reason(), Optional("action")));
            case "equipment-recover":
            case "chamber-recover":
            case "ack-fault":
            case "clear-fault":
                var faultId = payload.TryGetProperty("faultId", out var identity) && identity.ValueKind == JsonValueKind.String &&
                    identity.GetString() is { Length: > 0 and <= 512 } key ? key : throw new ArgumentException("Missing faultId.");
                var current = Required<EquipmentState>(EquipmentState.Key(equipment)).FaultHistory?.SingleOrDefault(f => f.Id == faultId);
                if (current is null || current.ClearedAt != null || current.Version != Number("version") ||
                    action == "ack-fault" && current.AcknowledgedAt != null)
                    throw new InvalidOperationException("Fault missing, inactive or stale. Refresh the incident.");
                if (!Flag("confirmed", true)) throw new ArgumentException("Explicit confirmation required.");
                if (action == "equipment-recover" && current.Chamber != null ||
                    action == "chamber-recover" && (current.Chamber == null || Require("chamberId") != current.Chamber.Value.Value) ||
                    payload.TryGetProperty("chamberId", out _) && Require("chamberId") != current.Chamber?.Value ||
                    payload.TryGetProperty("cause", out _) && Require("cause") != current.Cause)
                    throw new InvalidOperationException("Fault scope mismatch.");
                var decision = new FaultDecision(equipment, faultId, current.Version, Reason(), true, actor, current.Chamber, current.Cause);
                return action == "ack-fault" ? Send(EquipmentModule.Acknowledge, equipment.Value, decision) :
                    Send(EquipmentCommands.Recover, equipment.Value, new SetFault(equipment, current.Chamber, current.Cause)
                    { Decision = decision, RecoveryReason = reason });
            case "equipment-fault":
            case "chamber-fault":
                ChamberId? chamber = action == "chamber-fault" ? new(Require("chamberId")) : null;
                return Send(EquipmentCommands.Fault, equipment.Value, new SetFault(equipment, chamber, Reason()));
            case "process-pause":
            case "process-resume":
                return Send(EquipmentModule.OperatorCommand,Require("equipmentId"),
                    new EquipmentModule.OperatorRequest(equipment,action=="process-pause"));
            case "equipment-local":
            case "equipment-remote":
                return Send(EquipmentCommands.ChangeControl, Require("equipmentId"), new SetEquipmentControl(equipment,
                    action == "equipment-local" ? EquipmentControl.Local : EquipmentControl.Remote));
            case "maintenance-on":
            case "maintenance-off":
                return Send(EquipmentCommands.ChangeMaintenance, Require("equipmentId"), new SetEquipmentMaintenance(equipment,
                    action == "maintenance-on" ? EquipmentMaintenance.Active : EquipmentMaintenance.Clear));
            case "query-carrier":
            case "query-job":
            case "abort-job":
                Required<EquipmentState>(EquipmentState.Key(equipment));
                var service = action switch
                {
                    "query-carrier" => EquipmentServices.ReadCarrier, "query-job" => EquipmentServices.ReadControlJob,
                    _ => EquipmentServices.AbortControlJob
                };
                return Send(EapModule.Send, EapModule.StateKey, new EquipmentRequest(id, equipment, service,
                    action == "query-carrier" ? Encode(new CarrierPortQuery(new(Require("portId")))) :
                        Encode(new ControlJobRequest(Require("controlJobId")))));
            case "link-fault":
                if (equipment.Value != "") Required<EquipmentState>(EquipmentState.Key(equipment));
                return Send(EapModule.ArmFault, EapModule.StateKey, new LiveLinkFault(Require("mode"), Reason(),
                    Optional("equipmentId"), Optional("service"), Number("delayUs", 40)));
            case "oht-fault":
            case "oht-recover":
                var vehicle = Required<FleetState>(FleetModule.StateKey).Vehicles.SingleOrDefault(v => v.Id == Require("vehicleId"))
                    ?? throw new ArgumentException("Unknown OHT.");
                return Send(FleetCommands.SetHealth, FleetModule.StateKey, new SetFleetHealth(vehicle.Id,
                    action == "oht-fault" ? FleetHealth.Faulted : FleetHealth.Available,
                    trigger == "immediate" ? vehicle.Version : null));
            case "recover-transport":
                var execution = Required<FleetState>(FleetModule.StateKey).Executions.SingleOrDefault(e =>
                    e.Demand.OrderId == Require("orderId") && e.Phase == FleetPhase.RecoveryRequired)
                    ?? throw new ArgumentException("No interrupted transport execution.");
                var custody = Required<MaterialState>(MaterialModule.StateKey).FindCarrier(execution.Demand.Carrier)
                    ?? throw new ArgumentException("Missing confirmed custody.");
                return Send(FleetCommands.Recover, FleetModule.StateKey, new RecoverFleetTransport(execution.Demand.OrderId,
                    custody.Location, times.Timeout, execution.Version));
            case "set-endpoint":
                return Send(FleetCommands.SetEndpoint, FleetModule.StateKey,
                    new SetFleetEndpoint(Destination(), Flag("available", required: true)));
            case "transport":
                var ledger = Required<MaterialState>(MaterialModule.StateKey);
                var source = ledger.FindCarrier(new(Require("carrierId")));
                if (source == null || !Available(source, ledger, Required<MesState>(MesModule.StateKey),
                    Read<McsState>(state, McsModule.StateKey) ?? McsState.Empty))
                    throw new ArgumentException("Manual transport requires unclaimed stock.");
                return Send(McsCommands.Request, McsModule.StateKey, new TransportDemand("manual/" + id, source.Id, source.Location,
                    Destination(), Priority(), new(Number("timeoutUs", times.Timeout.Microseconds)),
                    times.PickupDelay, times.DockDelay, times.CompletionDelay));
            case "cancel-transport":
                var order = Required<McsState>(McsModule.StateKey).Orders.SingleOrDefault(o => o.OrderId == Require("orderId"))
                    ?? throw new ArgumentException("Missing order.");
                if (!order.OrderId.StartsWith("manual/", StringComparison.Ordinal) || order.ExecutionId != null)
                    throw new ArgumentException("Only unassigned manual orders can be cancelled.");
                return Send(McsCommands.Cancel, McsModule.StateKey,
                    new TransportInterventionRequest(order.OrderId, Number("version"), null, Reason()));
            default:
                throw new ArgumentException("Unsupported manufacturing action.");
        }

        CommandEnvelope Send(string type, string target, object value)
        {
            var input = new CommandEnvelope(id, type, 1, target, "studio/" + actor, now, EventPhase.Domain,
                Encode(value), CorrelationId: id);
            if (trigger == "immediate") return input;
            if (action is not ("equipment-fault" or "chamber-fault" or "oht-fault" or "link-fault"))
                throw new ArgumentException("Only fault creation can be deferred.");
            var due = trigger == "atTime" ? new SimTime(Number("atUs")) : now;
            if (due < now || due.Microseconds > scenario.Logistics.Scenario.UntilMicroseconds)
                throw new ArgumentException("Fault time is outside the remaining simulation window.");
            return LiveFaultRules.Create(input, trigger, due);
        }
        string NewIdentity(string key)
        {
            var value = Require(key);
            var ledger = Required<MaterialState>(MaterialModule.StateKey);
            if (value.Any(char.IsControl) || value.Contains('/') ||
                Required<MesState>(MesModule.StateKey).Lots.Any(l => l.Definition.Id == value) ||
                ledger.Carriers.Any(c => c.Id.Value == value) || ledger.Wafers.Any(w => w.Id.Value == value) ||
                scenario.Logistics.Scenario.Equipment.Any(e => e.Id.Value == value ||
                    e.LoadPorts.Any(p => p.Id.Value == value) || e.Chambers.Any(c => c.Id.Value == value)) ||
                scenario.Logistics.Fleet.Vehicles.Any(v => v.Id == value))
                throw new ArgumentException("Object ID is invalid or already in use.");
            return value;
        }
        T Required<T>(string key) where T : class => Read<T>(state, key) ?? throw new ArgumentException("Unavailable resource " + key);
        CarrierLocation Destination() => scenario.Logistics.Fleet.Endpoints.Select(e => e.Location).SingleOrDefault(d =>
            d.Owner == Require("owner") && d.Slot == Number("slot") && (Optional("kind") == null || Optional("kind") == d.Kind.ToString()))
            ?? throw new ArgumentException("Unknown destination.");
        string Reason() => !string.IsNullOrWhiteSpace(reason) && reason.Length <= 256 ? reason : throw new ArgumentException("A reason is required.");
        string? Optional(string key) => payload.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String &&
            field.GetString()?.Trim() is { Length: > 0 and <= 128 } value ? value : null;
        string Require(string key) => Optional(key) ?? throw new ArgumentException("Missing or invalid " + key);
        long Number(string key, long? fallback = null) => payload.TryGetProperty(key, out var field)
            ? field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var n) && n is >= 0 and <= 1000000000
                ? n : throw new ArgumentException("Invalid " + key)
            : fallback ?? throw new ArgumentException("Missing " + key);
        int Priority() => checked((int)Number("priority", 3));
        bool Flag(string key, bool required = false) => payload.TryGetProperty(key, out var field)
            ? field.ValueKind is JsonValueKind.True or JsonValueKind.False ? field.GetBoolean() : throw new ArgumentException("Invalid " + key)
            : !required ? false : throw new ArgumentException("Missing " + key);
    }

    private static JsonElement Encode(object model) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(model));
    private static T? Read<T>(SimulationCheckpoint state, string key) where T : class =>
        state.State.Get(key) is { } value ? CanonicalJson.Deserialize<T>(value) : null;
    private static bool Qualified(Gate3bScenarioConfiguration scenario, RouteDefinition route) =>
        route.Operations.All(op => (scenario.Mes.Tools ?? []).Any(t => t.Group == op.EquipmentGroup &&
            scenario.Logistics.Scenario.Equipment.Any(e => e.Id == t.Equipment && e.RecipeIds.Contains(op.RecipeId) &&
                e.Chambers.Any(c => c.Recipes.Any(r => r.RecipeId == op.RecipeId)))));
    private static IEnumerable<CarrierLocation> ReceivingBays(SimulationCheckpoint state)
    {
        var ledger = Read<MaterialState>(state, MaterialModule.StateKey);
        var mes = Read<MesState>(state, MesModule.StateKey);
        var fleet = Read<FleetState>(state, FleetModule.StateKey);
        var orders = Read<McsState>(state, McsModule.StateKey) ?? McsState.Empty;
        if (ledger == null || mes == null || fleet == null) return [];
        return fleet.Definition.Endpoints.Select(e => e.Location).Where(b => b.Kind == CarrierLocationKind.StockerSlot &&
            !fleet.UnavailableEndpoints.Contains(b) && !mes.Lots.Any(l => l.Home == b) &&
            ledger.Carriers.All(c => c.Location != b) && orders.Orders.All(o => o.IsTerminal || o.Destination != b) &&
            ledger.CarrierReservations.All(r => r.Source != b && r.Destination != b));
    }
    private static bool Available(CarrierRecord c, MaterialState ledger, MesState? mes, McsState orders) =>
        c.Location.Kind is CarrierLocationKind.StockerSlot or CarrierLocationKind.BufferSlot &&
        orders.Orders.All(o => o.Demand.Carrier != c.Id || o.IsTerminal) &&
        mes != null && mes.Lots.All(l => l.Definition.Carrier != c.Id) &&
        ledger.CarrierReservations.All(r => r.Carrier != c.Id) &&
        ledger.ReadSlotMap(c.Id) is { Occupied.Length: > 0 } slots && slots.Occupied.Length <= c.Capacity;
}
