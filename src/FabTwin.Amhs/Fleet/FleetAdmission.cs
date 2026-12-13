using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Amhs;

public sealed partial class FleetModule
{
    public static string? DispatchRejection(IReadView view, EquipmentId equipment, LoadPortId port, CarrierLocation source)
    {
        var destination = new CarrierLocation(CarrierLocationKind.LoadPort, port.Value, 1);
        if (Read(view) is not { } fleet || !fleet.Definition.Endpoints.Any(endpoint => endpoint.Location == source) ||
            !fleet.Definition.Endpoints.Any(endpoint => endpoint.Location == destination &&
                endpoint.Port == new E84PortTarget(equipment, port)))
            return "transport-endpoint-not-configured";
        return fleet.UnavailableEndpoints.Contains(source) || fleet.UnavailableEndpoints.Contains(destination)
            ? "transport-endpoint-unavailable" : null;
    }
}
