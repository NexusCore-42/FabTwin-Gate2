using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Material;

public sealed partial class MaterialModule : FabTwin.Contracts.Logistics.IFleetMaterialPort, IStateReducer
{
    public const string StateKey = "material/ledger";
    public const string SeedCommand = "material.seed";
    public const string SeededFact = "material.seeded";
    public const string WafersMovedFact = "material.wafers-moved";
    public const string TransferStartedFact = "material.wafer-transfer-started";
    public const string TransferCompletedFact = "material.wafer-transfer-completed";

    public MaterialModule()
    {
        Handlers = ImmutableDictionary<string, ICommandHandler>.Empty.Add(SeedCommand, new SeedHandler())
            .Add(AdmitCommand, new AdmissionHandler(this));
    }

    public IReadOnlyDictionary<string, ICommandHandler> Handlers { get; }

    public MaterialState Read(IReadView view) => ReadMaterial(view.Get(StateKey));

    public string? MoveWafers(IReadView view, ITransitionDraft draft, IReadOnlyList<WaferMove> moves) =>
        PlanTransfer(view, draft, WafersMovedFact, new([.. moves], null, null));

    public string? BeginWaferTransfer(IReadView view, ITransitionDraft draft, WaferMove toEffector,
        WaferLocation destination, string reservationId)
    {
        if (toEffector.To.Kind != WaferLocationKind.RobotEndEffector || toEffector.To == destination ||
            toEffector.From == destination)
            return "A transfer must use a robot end effector and a distinct destination.";

        return PlanTransfer(view, draft, TransferStartedFact,
            new([toEffector], new WaferReservation(reservationId, toEffector.Wafer, destination), null));
    }

    public string? CompleteWaferTransfer(IReadView view, ITransitionDraft draft, WaferMove toDestination,
        string reservationId)
    {
        if (toDestination.From.Kind != WaferLocationKind.RobotEndEffector)
            return "A transfer must complete from a robot end effector.";

        return PlanTransfer(view, draft, TransferCompletedFact, new([toDestination], null, reservationId));
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (!string.Equals(fact.Module, "material", StringComparison.Ordinal))
            return state;

        var current = state.Get(StateKey);
        MaterialState material;
        switch (fact.Type)
        {
            case SeededFact:
                if (current is not null)
                    throw new InvalidDataException("Material has already been initialized.");
                var seed = CanonicalJson.Deserialize<MaterialSeed>(fact.Payload);
                EnsureValid(ValidateSeed(seed));
                material = new(seed.Carriers, seed.Wafers, seed.EquipmentPositions, seed.CarrierPositions, []);
                break;
            case WafersMovedFact:
            case TransferStartedFact:
            case TransferCompletedFact:
                if (current is null)
                    throw new InvalidDataException("Material must be initialized before moving wafers.");
                material = ReadMaterial(current);
                var transfer = CanonicalJson.Deserialize<TransferFact>(fact.Payload);
                EnsureValid(ValidateTransfer(material, transfer));
                material = ApplyTransfer(material, transfer);
                break;
            case CarrierReservedFact:
            case CarrierMovedFact:
            case CarrierReleasedFact:
            case CarrierRetargetedFact:
                if (current is null)
                    throw new InvalidDataException("Material must be initialized before transporting carriers.");
                material = ApplyCarrierFact(fact, ReadMaterial(current));
                break;
            case AdmissionFact:
                if (current is null)
                    throw new InvalidDataException("External admission requires an initialized factory.");
                material = ReadMaterial(current);
                var receipt = CanonicalJson.Deserialize<ExternalAdmission>(fact.Payload);
                EnsureValid(AdmissionError(material, receipt));
                material = material with
                {
                    Carriers = material.Carriers.Add(receipt.Carrier),
                    Wafers = material.Wafers.AddRange(receipt.Wafers)
                };
                break;
            default:
                throw new InvalidDataException($"Unknown material fact '{fact.Type}'.");
        }

        return state.Set(StateKey, JsonSerializer.SerializeToElement(material, SerializerOptions));
    }

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private string? PlanTransfer(IReadView view, ITransitionDraft draft, string type, TransferFact transfer)
    {
        if (view.Get(StateKey) is null)
            return "Material must be initialized before moving wafers.";

        var violation = ValidateTransfer(Read(view), transfer);
        if (violation is not null)
            return violation;

        draft.Publish(new FactDraft(type, 1, StateKey, "material", JsonSerializer.SerializeToElement(transfer, SerializerOptions)));
        return null;
    }

    private static MaterialState ApplyTransfer(MaterialState state, TransferFact transfer)
    {
        var targets = transfer.Moves.ToDictionary(move => move.Wafer);
        var wafers = state.Wafers.Select(wafer => targets.TryGetValue(wafer.Id, out var move)
            ? wafer with { Location = move.To, Version = checked(wafer.Version + 1) }
            : wafer).ToImmutableArray();
        var reservations = state.WaferReservations;
        if (transfer.Reserve is { } reserved)
            reservations = reservations.Add(reserved);
        if (transfer.ReleaseId is { } release)
            reservations = [.. reservations.Where(item => item.Id != release)];

        return state with { Wafers = wafers, WaferReservations = reservations };
    }

    private static string? ValidateSeed(MaterialSeed seed)
    {
        if (seed.Carriers.IsDefault || seed.Wafers.IsDefault || seed.EquipmentPositions.IsDefault ||
            seed.CarrierPositions.IsDefault)
            return "Material arrays must be provided.";

        if (seed.EquipmentPositions.Any(p => !ValidPosition(p) || p.Kind == WaferLocationKind.CarrierSlot) ||
            seed.EquipmentPositions.Distinct().Count() != seed.EquipmentPositions.Length)
            return "Invalid or duplicate configured wafer position.";
        if (seed.CarrierPositions.Any(p => p is null || !Enum.IsDefined(p.Kind) || !ValidId(p.Owner) || p.Slot <= 0) ||
            seed.CarrierPositions.Distinct().Count() != seed.CarrierPositions.Length)
            return "Invalid or duplicate configured carrier position.";

        var carriers = new Dictionary<CarrierId, CarrierRecord>();
        var carrierLocations = new HashSet<CarrierLocation>();
        foreach (var carrier in seed.Carriers)
        {
            if (carrier is null || !ValidId(carrier.Id.Value) || carrier.Capacity is <= 0 or > 25 || carrier.Version != 0 ||
                !carriers.TryAdd(carrier.Id, carrier))
                return "Invalid or duplicate carrier identity or capacity.";
            if (carrier.Location is null || !seed.CarrierPositions.Contains(carrier.Location) ||
                !carrierLocations.Add(carrier.Location))
                return "Invalid or occupied carrier position.";
        }

        var waferIds = new HashSet<WaferId>();
        var waferLocations = new HashSet<WaferLocation>();
        var state = new MaterialState(seed.Carriers, seed.Wafers, seed.EquipmentPositions, seed.CarrierPositions, []);
        foreach (var wafer in seed.Wafers)
        {
            if (wafer is null || !ValidId(wafer.Id.Value) || wafer.Version != 0 || !waferIds.Add(wafer.Id))
                return "Invalid or duplicate wafer identity.";
            if (!LegalWaferPosition(state, wafer.Location) || !waferLocations.Add(wafer.Location))
                return "Invalid or occupied wafer position in the slot map.";
        }

        return null;
    }

    private static string? ValidateTransfer(MaterialState state, TransferFact transfer)
    {
        if (transfer.Moves.IsDefaultOrEmpty)
            return "At least one wafer move is required.";
        var moving = new HashSet<WaferId>();
        var targets = new HashSet<WaferLocation>();
        var reservations = state.WaferReservations;

        if (transfer.ReleaseId is { } release)
        {
            var selected = reservations.FirstOrDefault(item => item.Id == release);
            if (selected is null || transfer.Moves.Length != 1 ||
                transfer.Moves[0].Wafer != selected.Wafer || transfer.Moves[0].To != selected.Destination)
                return "The wafer transfer reservation does not match this completion.";
        }

        foreach (var move in transfer.Moves)
        {
            if (move is null || !moving.Add(move.Wafer))
                return "A wafer can move at most once per batch.";
            var wafer = state.FindWafer(move.Wafer);
            if (wafer is null || wafer.Location != move.From ||
                move.ExpectedVersion is { } version && wafer.Version != version || wafer.Version == long.MaxValue)
                return "The wafer source or version is stale.";
            if (move.From == move.To || !LegalWaferPosition(state, move.To) || !targets.Add(move.To))
                return "Invalid or duplicate wafer destination.";
            if (reservations.Any(item => item.Id != transfer.ReleaseId &&
                (item.Destination == move.To || item.Wafer == move.Wafer)))
                return "A wafer or its destination has an active reservation.";
        }

        if (state.Wafers.Any(wafer => !moving.Contains(wafer.Id) && targets.Contains(wafer.Location)))
            return "A wafer destination is occupied.";

        if (transfer.Reserve is { } reservation &&
            (!ValidId(reservation.Id) || !moving.Contains(reservation.Wafer) ||
             !LegalWaferPosition(state, reservation.Destination) || targets.Contains(reservation.Destination) ||
             reservations.Any(item => item.Id == reservation.Id || item.Destination == reservation.Destination) ||
             state.Wafers.Any(wafer => wafer.Location == reservation.Destination)))
            return "The target wafer position cannot be reserved.";

        return null;
    }

    private static MaterialState ReadMaterial(JsonElement? value) => value is { } element
        ? CanonicalJson.Deserialize<MaterialState>(element)
        : MaterialState.Empty;

    private static bool LegalWaferPosition(MaterialState state, WaferLocation? position)
    {
        if (!ValidPosition(position))
            return false;
        if (position!.Kind != WaferLocationKind.CarrierSlot)
            return state.EquipmentPositions.Contains(position);
        return position.Position.Length == 0 && state.FindCarrier(new CarrierId(position.Owner)) is { } carrier &&
            position.Slot <= carrier.Capacity;
    }

    private static bool ValidPosition(WaferLocation? position) => position is not null && Enum.IsDefined(position.Kind) &&
        ValidId(position.Owner) && position.Position is not null &&
        (position.Kind == WaferLocationKind.CarrierSlot || ValidId(position.Position)) && position.Slot > 0;

    private static bool ValidId(string? value) => !string.IsNullOrWhiteSpace(value);

    private static void EnsureValid(string? violation)
    {
        if (violation is not null)
            throw new InvalidDataException(violation);
    }

    private sealed record TransferFact(
        ImmutableArray<WaferMove> Moves, WaferReservation? Reserve, string? ReleaseId);

    private sealed class SeedHandler : ICommandHandler<MaterialSeed>
    {
        public void Plan(MaterialSeed command, IReadView view, ITransitionDraft draft)
        {
            var failure = view.Get(StateKey) is not null ? "Material has already been initialized." : ValidateSeed(command);
            if (failure is not null)
            {
                draft.Reject(failure);
                return;
            }

            draft.Publish(new FactDraft(SeededFact, 1, StateKey, "material",
                JsonSerializer.SerializeToElement(command, SerializerOptions)));
        }
    }
}
