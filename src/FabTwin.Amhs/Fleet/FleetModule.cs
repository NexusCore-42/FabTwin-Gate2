using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Amhs;

public sealed partial class FleetModule : ICommandHandler, IStateReducer, IDispatchPlanner, ITransportRecoveryPort
{
    public const string StateKey = "amhs/fleet";
    public const string ConfiguredFact = "FleetConfigured";
    public const string RequestedFact = "FleetTransportRequested";
    public const string AssignedFact = "FleetTransportAssigned";
    public const string HealthFact = "FleetVehicleHealthChanged";

    private readonly IFleetMaterialPort _material;
    private readonly IE84EquipmentEndpoint _equipment;

    public FleetModule(IMaterialCarrierTransitions material, IE84EquipmentEndpoint equipment)
    {
        _material = material as IFleetMaterialPort ??
            throw new ArgumentException("Fleet requires the Material reservation validation port.", nameof(material));
        _equipment = equipment ?? throw new ArgumentNullException(nameof(equipment));
        Handlers = new[] { FleetCommands.Configure, FleetCommands.Request, FleetCommands.SetHealth, FleetCommands.SetEndpoint, FleetCommands.Assign,
            FleetCommands.Enter, FleetCommands.Arrive, FleetCommands.Reach, FleetCommands.Handoff, FleetCommands.Timeout,
            FleetCommands.Recover, FleetCommands.CancelAtNode }
            .ToImmutableDictionary(type => type, _ => (ICommandHandler)this, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, ICommandHandler> Handlers { get; }

    public static string? Validate(FleetDefinition definition) => FleetTopology.Validate(definition);
    public static FleetState? Read(IReadView view) => view.Get(StateKey) is { } value
        ? CanonicalJson.Deserialize<FleetState>(value) : null;

    public FleetLoad LoadState(IReadView view, string vehicleId) =>
        _material.Read(view).Carriers.Any(item => item.Location == LoadSlot(vehicleId)) ? FleetLoad.Carrying : FleetLoad.Empty;

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var state = Read(view);
        if (command.Type == FleetCommands.Configure)
        {
            var config = CanonicalJson.Deserialize<FleetDefinition>(command.Payload);
            if (state is not null)
                draft.Reject("The fleet is already configured.");
            else if (Validate(config) is { } error)
                draft.Reject(error);
            else
                Configure(config, view, draft);
            return;
        }
        if (state is null)
        {
            draft.Reject("The fleet is not configured.");
            return;
        }

        if (command.Type is not (FleetCommands.Request or FleetCommands.SetHealth or FleetCommands.SetEndpoint or FleetCommands.Recover) &&
            command.CausationId is null)
        {
            draft.Reject("Only the simulation may execute internal fleet commands.");
            return;
        }

        switch (command.Type)
        {
            case FleetCommands.Request:
                if (Enqueue(state, CanonicalJson.Deserialize<TransportDemand>(command.Payload), view, draft) is { } error)
                    draft.Reject(error);
                break;
            case FleetCommands.SetHealth:
                SetHealth(state, CanonicalJson.Deserialize<SetFleetHealth>(command.Payload), view, draft);
                break;
            case FleetCommands.SetEndpoint:
                ChangeEndpoint(state, CanonicalJson.Deserialize<SetFleetEndpoint>(command.Payload), view, draft);
                break;
            case FleetCommands.Assign:
                Assign(state, CanonicalJson.Deserialize<Assignment>(command.Payload), view, draft);
                break;
            case FleetCommands.Enter:
                EnterSegment(state, CanonicalJson.Deserialize<TrafficStep>(command.Payload), view, draft);
                break;
            case FleetCommands.Arrive:
                ExitSegment(state, CanonicalJson.Deserialize<SegmentArrival>(command.Payload), view, draft);
                break;
            case FleetCommands.Reach:
                ReachEndpoint(state, CanonicalJson.Deserialize<EndpointStep>(command.Payload), view, draft);
                break;
            case FleetCommands.Handoff:
                FinishHandoff(state, CanonicalJson.Deserialize<EndpointStep>(command.Payload), view, draft);
                break;
            case FleetCommands.Timeout:
                OnDeadline(state, CanonicalJson.Deserialize<DeadlineStep>(command.Payload), view, draft);
                break;
            case FleetCommands.Recover:
                Recover(state, CanonicalJson.Deserialize<RecoverFleetTransport>(command.Payload), view, draft);
                break;
            case FleetCommands.CancelAtNode:
                CancelAtNode(state, CanonicalJson.Deserialize<EndpointStep>(command.Payload), view, draft);
                break;
        }
    }

    public CommandEnvelope? Propose(IReadView view)
    {
        if (Read(view) is not { } state)
            return null;
        if (ProposeCancellation(state, view) is { } cancellation)
            return cancellation;
        if (FindAssignment(state, view) is not { } choice)
            return ProposeEndpoint(state, view) ?? ProposeTraffic(state, view);
        string id = FormattableString.Invariant($"fleet-assign/{view.StateVersion}");
        return new CommandEnvelope(id, FleetCommands.Assign, 1, StateKey, "amhs-fleet", view.Now, EventPhase.Domain,
            Encode(choice), CorrelationId: choice.OrderId);
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (fact.Module != "fleet")
            return state;
        if (fact.Type == ConfiguredFact && state.Get(StateKey) is null)
        {
            var definition = CanonicalJson.Deserialize<FleetDefinition>(fact.Payload);
            if (Validate(definition) is { } error)
                throw new InvalidDataException(error);
            var vehicles = definition.Vehicles.OrderBy(vehicle => vehicle.Id, StringComparer.Ordinal)
                .Select(vehicle => new FleetVehicle(vehicle.Id, vehicle.InitialNode, null, vehicle.InitialHealth,
                    FleetMotion.Idle, null, 0, fact.OccurredAt)).ToImmutableArray();
            return state.Set(StateKey, Encode(new FleetState(definition, vehicles, [], [])));
        }

        if (state.Get(StateKey) is not { } value || fact.Type is not (RequestedFact or AssignedFact or HealthFact or
            SegmentEnteredFact or SegmentExitedFact or HandoffStartedFact or PickedUpFact or DeliveryStartedFact or
            DeliveredFact or CompletedFact or RecoveryRequiredFact or EndpointChangedFact or CancelRequestedFact or
            CancelledFact or ReassignedFact or RedirectedFact or ResumedFact))
            throw new InvalidDataException("Invalid fleet fact or missing fleet configuration.");
        var previous = CanonicalJson.Deserialize<FleetState>(value);
        var change = CanonicalJson.Deserialize<FleetChange>(fact.Payload);
        var updated = previous with
        {
            Vehicles = Upsert(previous.Vehicles, change.Vehicle, item => item.Id),
            Requests = Upsert(previous.Requests, change.Request, item => item.Demand.OrderId),
            Executions = Upsert(previous.Executions, change.Execution, item => item.Id),
            UnavailableEndpoints = change.Endpoint is null ? previous.UnavailableEndpoints :
                change.Endpoint.Available ? previous.UnavailableEndpoints.Remove(change.Endpoint.Location) :
                    previous.UnavailableEndpoints.Add(change.Endpoint.Location)
        };
        return state.Set(StateKey, Encode(updated));
    }

    private void Configure(FleetDefinition config, IReadView view, ITransitionDraft draft)
    {
        var ledger = _material.Read(view);
        if (config.Endpoints.Any(endpoint => !ledger.CarrierPositions.Contains(endpoint.Location)) ||
            config.Vehicles.Any(vehicle => !ledger.CarrierPositions.Contains(LoadSlot(vehicle.Id))) ||
            ledger.Carriers.Any(carrier => carrier.Location.Kind == CarrierLocationKind.Oht))
        {
            draft.Reject("Fleet initialization requires declared Material slots and empty OHTs.");
            return;
        }
        Publish(draft, ConfiguredFact, config);
    }

    public string? RequestTransport(TransportDemand demand, IReadView view, ITransitionDraft draft) =>
        Read(view) is { } state ? Enqueue(state, demand, view, draft) : "The fleet is not configured.";

    private string? Enqueue(FleetState state, TransportDemand demand, IReadView view, ITransitionDraft draft)
    {
        if (string.IsNullOrWhiteSpace(demand.OrderId) || state.Requests.Any(item => item.Demand.OrderId == demand.OrderId) ||
            state.Requests.Any(item => item.Demand.Carrier == demand.Carrier && IsOpen(state, item)) ||
            demand.Source is null || demand.Destination is null || demand.Source == demand.Destination ||
            Endpoint(state, demand.Source) is null || Endpoint(state, demand.Destination) is null ||
            _material.Read(view).FindCarrier(demand.Carrier)?.Location != demand.Source || demand.Timeout.Microseconds == 0)
            return "The transport ID, carrier custody, endpoints, or timeout is invalid.";
        Publish(draft, RequestedFact, new FleetChange(Request: new(demand, view.Now, view.StateVersion)));
        return null;
    }

    public TransportProgress? ReadProgress(IReadView view, string orderId)
    {
        if (Read(view) is not { } state || state.Requests.SingleOrDefault(item => item.Demand.OrderId == orderId) is not { } request)
            return null;
        if (request.ExecutionId is null)
            return new(orderId, null, null, request.Cancelled ? TransportPhase.Cancelled : TransportPhase.WaitingForResources,
                0, request.Demand.Destination, false,
                StorageWait(state, _material.Read(view), request)?.Reason);

        var work = state.Executions.Single(item => item.Id == request.ExecutionId);
        var phase = work.Phase switch
        {
            FleetPhase.ToSource => TransportPhase.Assigned,
            FleetPhase.PickingUp or FleetPhase.SourceHandshake => TransportPhase.PickingUp,
            FleetPhase.ToDestination => TransportPhase.InTransit,
            FleetPhase.DroppingOff or FleetPhase.DestinationHandshake => TransportPhase.Delivering,
            FleetPhase.Completed => TransportPhase.Completed,
            FleetPhase.Cancelled => TransportPhase.Cancelled,
            FleetPhase.Failed => TransportPhase.Failed,
            FleetPhase.RecoveryRequired => TransportPhase.RecoveryRequired,
            _ => throw new InvalidDataException("Unknown fleet execution phase.")
        };
        if (work.CancellationRequested && !IsTerminal(work.Phase) &&
            work.Phase != FleetPhase.RecoveryRequired && work.RoutedDestination is null)
            phase = TransportPhase.CancelRequested;
        return new(orderId, work.Id, work.ReservationId, phase, work.Version, Destination(work),
            work.Phase == FleetPhase.Completed && work.FinishedAt is not null, work.Failure);
    }

    private static bool IsOpen(FleetState state, FleetRequest request) =>
        !request.Cancelled && (request.ExecutionId is null || state.Executions.Any(item => item.Id == request.ExecutionId && !IsTerminal(item.Phase)));

    internal static bool IsTerminal(FleetPhase phase) => phase is FleetPhase.Completed or FleetPhase.Cancelled or FleetPhase.Failed;

    private void SetHealth(FleetState state, SetFleetHealth command, IReadView view, ITransitionDraft draft)
    {
        var vehicle = state.Vehicles.SingleOrDefault(item => item.Id == command.VehicleId);
        if (vehicle is null || !Enum.IsDefined(command.Health) || vehicle.Health == command.Health ||
            command.ExpectedVersion is { } version && vehicle.Version != version)
        {
            draft.Reject("Vehicle, new health, or expected version is invalid.");
            return;
        }
        if (vehicle.ExecutionId is { } executionId && command.Health != FleetHealth.Available &&
            state.Executions.Single(item => item.Id == executionId) is { Phase: not FleetPhase.RecoveryRequired } execution)
        {
            StopForRecovery(view, draft, execution, vehicle with { Health = command.Health }, "Vehicle became unavailable.");
            return;
        }
        Publish(draft, HealthFact, new FleetChange(vehicle with
        {
            Health = command.Health, Version = checked(vehicle.Version + 1), WaitingSince = view.Now
        }));
    }

    private Assignment? FindAssignment(FleetState state, IReadView view)
    {
        var emptyVehicles = state.Vehicles.Where(item => item is
            { Health: FleetHealth.Available, ExecutionId: null, Node: not null }).ToArray();
        foreach (var request in state.Requests.Where(item => item.ExecutionId is null && !item.Cancelled)
            .OrderByDescending(item => item.Demand.Priority).ThenBy(item => item.RequestedAt)
            .ThenBy(item => item.Sequence).ThenBy(item => item.Demand.OrderId, StringComparer.Ordinal))
        {
            if (state.UnavailableEndpoints.Contains(request.Demand.Source) || state.UnavailableEndpoints.Contains(request.Demand.Destination))
                continue;
            var source = Endpoint(state, request.Demand.Source)!;
            string id = ExecutionId(request);
            var candidate = emptyVehicles.Where(vehicle => vehicle.Id != request.ExcludedVehicle).Select(vehicle =>
                (Vehicle: vehicle, Route: FleetTopology.Route(state.Definition, vehicle.Node!, source.Node)))
                .Where(item => !item.Route.IsDefault)
                .OrderBy(item => item.Route.Sum(segment => segment.Duration.Microseconds))
                .ThenBy(item => item.Vehicle.Id, StringComparer.Ordinal)
                .FirstOrDefault(item => _material.CheckCarrierReservation(view, Lease(request.Demand, id, item.Vehicle.Id, view.Now)) is null);
            if (candidate.Vehicle is not null)
                return new(request.Demand.OrderId, candidate.Vehicle.Id);
        }
        return null;
    }

    private void Assign(FleetState state, Assignment planned, IReadView view, ITransitionDraft draft)
    {
        if (planned != FindAssignment(state, view))
        {
            draft.Reject("The proposed transport assignment no longer matches the fleet state.");
            return;
        }
        var request = state.Requests.Single(item => item.Demand.OrderId == planned.OrderId);
        var vehicle = state.Vehicles.Single(item => item.Id == planned.VehicleId);
        string id = ExecutionId(request);
        var lease = Lease(request.Demand, id, vehicle.Id, view.Now);
        if (_material.ReserveCarrier(view, draft, lease) is { } error)
        {
            draft.Reject(error);
            return;
        }
        var execution = new FleetExecution(id, request.Demand, vehicle.Id, FleetPhase.ToSource, lease.ReservationId, 1, view.Now,
            Deadline: view.Now + request.Demand.Timeout);
        Publish(draft, AssignedFact, new FleetChange(
            vehicle with { Motion = FleetMotion.WaitingForTraffic, ExecutionId = id, Version = checked(vehicle.Version + 1), WaitingSince = view.Now },
            request with { ExecutionId = id }, execution));
        ScheduleDeadline(draft, execution);
    }

    private static string ExecutionId(FleetRequest request) =>
        FormattableString.Invariant($"execution/{request.Demand.OrderId.Length}/{request.Demand.OrderId}/{request.Attempt}");

    private static CarrierReservation Lease(TransportDemand demand, string execution, string vehicle, SimTime time) =>
        new($"fleet/{execution}/custody/1", demand.Carrier, demand.Source, LoadSlot(vehicle), demand.Destination,
            new CustodyReservationStamp(demand.OrderId, execution, 1, time));

    internal static CarrierLocation LoadSlot(string vehicle) => new(CarrierLocationKind.Oht, vehicle, 1);
    private static TransportEndpoint? Endpoint(FleetState state, CarrierLocation location) =>
        state.Definition.Endpoints.SingleOrDefault(item => item.Location == location);

    private static ImmutableArray<T> Upsert<T>(ImmutableArray<T> items, T? replacement, Func<T, string> key) where T : class
    {
        if (replacement is null)
            return items;
        string id = key(replacement);
        var prior = items.SingleOrDefault(item => key(item) == id);
        return prior is null ? items.Add(replacement) : items.Replace(prior, replacement);
    }

    private static void Publish<T>(ITransitionDraft draft, string type, T change) =>
        draft.Publish(new FactDraft(type, 1, StateKey, "fleet", Encode(change)));

    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));
    private sealed record FleetChange(FleetVehicle? Vehicle = null, FleetRequest? Request = null, FleetExecution? Execution = null,
        SetFleetEndpoint? Endpoint = null);
    private sealed record Assignment(string OrderId, string VehicleId);
}
