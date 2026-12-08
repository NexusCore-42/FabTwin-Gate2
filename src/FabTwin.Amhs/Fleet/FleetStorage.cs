using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Amhs;

public sealed record FleetStorageWait(string OrderId, CarrierLocation Slot, SimTime Since, string Reason,
    ImmutableArray<CarrierId> Occupants, ImmutableArray<string> BlockingOrders);

public sealed partial class FleetModule
{
    public const string EndpointChangedFact = "FleetEndpointAvailabilityChanged";

    public static ImmutableArray<FleetStorageWait> StorageWaits(FleetState state, MaterialState ledger) =>
        [.. state.Requests.Where(request => request.ExecutionId is null && !request.Cancelled)
            .Select(request => StorageWait(state, ledger, request)).OfType<FleetStorageWait>()];

    private static FleetStorageWait? StorageWait(FleetState state, MaterialState ledger, FleetRequest request)
    {
        var destination = request.Demand.Destination;
        var occupants = ledger.Carriers.Where(carrier => carrier.Location == destination && carrier.Id != request.Demand.Carrier)
            .Select(carrier => carrier.Id).ToImmutableArray();
        var holders = ledger.CarrierReservations.Where(lease =>
                (lease.Destination == destination || occupants.Contains(lease.Carrier)) && lease.Stamp is not null)
            .Select(lease => lease.Stamp!.OrderId)
            .Concat(state.Requests.Where(candidate => candidate.Demand.Source == destination &&
                occupants.Contains(candidate.Demand.Carrier) && IsOpen(state, candidate)).Select(candidate => candidate.Demand.OrderId))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
        string? reason = state.UnavailableEndpoints.Contains(destination) ? "destination-unavailable"
            : !occupants.IsEmpty ? "destination-occupied"
            : !holders.IsEmpty ? "destination-reserved"
            : state.UnavailableEndpoints.Contains(request.Demand.Source) ? "source-unavailable" : null;
        return reason is null ? null : new(request.Demand.OrderId,
            reason == "source-unavailable" ? request.Demand.Source : destination, request.RequestedAt, reason, occupants, holders);
    }

    private void ChangeEndpoint(FleetState state, SetFleetEndpoint request, IReadView view, ITransitionDraft draft)
    {
        if (request.Location is null || Endpoint(state, request.Location) is null ||
            state.UnavailableEndpoints.Contains(request.Location) != request.Available)
        {
            draft.Reject("The endpoint does not exist or is already in the requested availability state.");
            return;
        }
        Publish(draft, EndpointChangedFact, new FleetChange(Endpoint: request));
        if (request.Available)
            return;

        foreach (var execution in state.Executions.Where(work => !IsTerminal(work.Phase) && work.Phase != FleetPhase.RecoveryRequired &&
            (Destination(work) == request.Location || work.Demand.Source == request.Location &&
                work.Phase is FleetPhase.ToSource or FleetPhase.PickingUp)))
        {
            var vehicle = state.Vehicles.Single(item => item.Id == execution.VehicleId);
            StopForRecovery(view, draft, execution, vehicle, "An assigned endpoint became unavailable.");
        }
    }
}
