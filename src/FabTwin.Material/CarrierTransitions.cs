using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Material;

public sealed partial class MaterialModule
{
    public const string CarrierReservedFact = "material.carrier-reserved";
    public const string CarrierMovedFact = "material.carrier-custody-transferred";
    public const string CarrierReleasedFact = "material.carrier-reservation-released";

    public string? ReserveCarrier(IReadView view, ITransitionDraft draft, CarrierReservation reservation) =>
        PublishCarrier(view, draft, CarrierReservedFact, reservation);

    public string? MoveReservedCarrier(IReadView view, ITransitionDraft draft, string reservationId,
        CarrierId carrier, CarrierLocation from, CarrierLocation to) =>
        PublishCarrier(view, draft, CarrierMovedFact, new CarrierMovement(reservationId, carrier, from, to));

    public string? ReleaseCarrierReservation(IReadView view, ITransitionDraft draft, string reservationId,
        CarrierId carrier, CarrierLocation confirmedLocation) =>
        PublishCarrier(view, draft, CarrierReleasedFact, new CarrierRelease(reservationId, carrier, confirmedLocation));

    private static string? PublishCarrier<T>(IReadView view, ITransitionDraft draft, string type, T change)
    {
        if (view.Get(StateKey) is not { } material)
            return "Material must be initialized before transporting carriers.";
        var fact = new FactDraft(type, 1, StateKey, "material", JsonSerializer.SerializeToElement(change, SerializerOptions));
        var reason = ValidateCarrierChange(type, fact.Payload, ReadMaterial(material));
        if (reason is null)
            draft.Publish(fact);
        return reason;
    }

    private static string? ValidateCarrierChange(string type, JsonElement payload, MaterialState state) => type switch
    {
        CarrierReservedFact => ValidateReservation(state, CanonicalJson.Deserialize<CarrierReservation>(payload)),
        CarrierMovedFact => ValidateMovement(state, CanonicalJson.Deserialize<CarrierMovement>(payload)),
        CarrierReleasedFact => ValidateRelease(state, CanonicalJson.Deserialize<CarrierRelease>(payload)),
        _ => "Unknown carrier fact."
    };

    private static string? ValidateReservation(MaterialState state, CarrierReservation reservation)
    {
        if (!ValidId(reservation.ReservationId) || state.UsedCarrierReservations.Contains(reservation.ReservationId) ||
            state.FindCarrier(reservation.Carrier) is not { } carrier || carrier.Location != reservation.Source ||
            reservation.Vehicle?.Kind != CarrierLocationKind.Oht || reservation.Destination is null ||
            reservation.Vehicle == reservation.Destination || reservation.Source == reservation.Destination)
            return "Invalid carrier reservation, reused token, or carrier no longer at the planned source.";

        if (!state.CarrierPositions.Contains(reservation.Vehicle) || !state.CarrierPositions.Contains(reservation.Destination) ||
            state.Carriers.Any(other => other.Id != reservation.Carrier &&
                (other.Location == reservation.Vehicle || other.Location == reservation.Destination)) ||
            state.CarrierReservations.Any(other => other.Carrier == reservation.Carrier ||
                other.Vehicle == reservation.Vehicle || other.Destination == reservation.Destination ||
                other.Destination == reservation.Vehicle || other.Vehicle == reservation.Destination))
            return "The vehicle or destination is occupied, reserved, or invalid.";

        return null;
    }

    private static string? ValidateMovement(MaterialState state, CarrierMovement move)
    {
        var reservation = state.CarrierReservations.FirstOrDefault(item => item.ReservationId == move.ReservationId);
        if (reservation is null || reservation.Carrier != move.Carrier ||
            state.FindCarrier(move.Carrier) is not { } carrier || carrier.Location != move.From || carrier.Version == long.MaxValue)
            return "The carrier custody or reservation no longer matches the movement.";

        bool validLeg = move.From != move.To &&
            (move.From == reservation.Source && move.To == reservation.Vehicle ||
             move.From == reservation.Vehicle && move.To == reservation.Destination);
        if (!validLeg || state.Carriers.Any(other => other.Location == move.To))
            return "The movement is outside the reserved itinerary or the destination is occupied.";

        return null;
    }

    private static string? ValidateRelease(MaterialState state, CarrierRelease release)
    {
        var reservation = state.CarrierReservations.FirstOrDefault(item => item.ReservationId == release.ReservationId);
        if (reservation is null || reservation.Carrier != release.Carrier ||
            state.FindCarrier(release.Carrier)?.Location != release.ConfirmedLocation ||
            release.ConfirmedLocation != reservation.Source && release.ConfirmedLocation != reservation.Vehicle &&
                release.ConfirmedLocation != reservation.Destination)
            return "The confirmation does not match the current reservation and physical custody.";

        return null;
    }

    private static MaterialState ApplyCarrierFact(Fact fact, MaterialState state)
    {
        EnsureValid(ValidateCarrierChange(fact.Type, fact.Payload, state));
        switch (fact.Type)
        {
            case CarrierReservedFact:
                var reservation = CanonicalJson.Deserialize<CarrierReservation>(fact.Payload);
                return state with
                {
                    CarrierReservations = state.CarrierReservations.Add(reservation),
                    UsedCarrierReservations = state.UsedCarrierReservations.Add(reservation.ReservationId)
                };
            case CarrierMovedFact:
                var move = CanonicalJson.Deserialize<CarrierMovement>(fact.Payload);
                return state with
                {
                    Carriers = state.Carriers.Select(carrier => carrier.Id == move.Carrier
                        ? carrier with { Location = move.To, Version = checked(carrier.Version + 1) }
                        : carrier).ToImmutableArray()
                };
            case CarrierReleasedFact:
                var release = CanonicalJson.Deserialize<CarrierRelease>(fact.Payload);
                return state with
                {
                    CarrierReservations = [.. state.CarrierReservations.Where(item => item.ReservationId != release.ReservationId)]
                };
            default:
                throw new InvalidDataException($"Unknown carrier fact '{fact.Type}'.");
        }
    }

    private sealed record CarrierMovement(string ReservationId, CarrierId Carrier, CarrierLocation From, CarrierLocation To);
    private sealed record CarrierRelease(string ReservationId, CarrierId Carrier, CarrierLocation ConfirmedLocation);
}
