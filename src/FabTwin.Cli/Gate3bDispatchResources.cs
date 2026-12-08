using FabTwin.Amhs;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;

namespace FabTwin.Cli;

internal sealed class Gate3bDispatchResources : IDispatchResources
{
    public string? Rejection(IReadView view, ProductionTool tool, string recipe, CarrierLocation source)
    {
        if (EquipmentModule.Read(view, tool.Equipment) is not { } equipment)
            return "equipment-not-configured";
        if (!equipment.CanAcceptWork || equipment.Control != EquipmentControl.Remote)
            return "equipment-not-ready";
        if (!equipment.Definition.RecipeIds.Contains(recipe, StringComparer.Ordinal) ||
            !equipment.Chambers.Any(chamber => chamber.Definition.Recipes.Any(capability => capability.RecipeId == recipe)))
            return "recipe-unqualified";
        if (!equipment.Chambers.Any(chamber => chamber.IsUsable && chamber.Work is null &&
                chamber.Definition.Recipes.Any(capability => capability.RecipeId == recipe)) ||
            !equipment.Robots.Any(robot => robot.Transfer is null))
            return "equipment-processing-resource-unavailable";

        var jobs = view.Get(EquipmentJobs.Key(tool.Equipment));
        if (jobs is { } encoded && CanonicalJson.Deserialize<EquipmentJobs>(encoded) is { } batch &&
            (batch.Active is not null || batch.ControlJobs.Any(job => job.Status is ControlJobStatus.Queued or ControlJobStatus.Running)))
            return "equipment-job-active";
        var behaviors = view.Get(BehaviorState.Key(tool.Equipment));
        if (behaviors is { } behavior && EquipmentModule.IsSpecialBusy(CanonicalJson.Deserialize<BehaviorState>(behavior)))
            return "equipment-special-run-active";
        if (!equipment.LoadPorts.Any(port => port.Definition.Id == tool.Port && port.ReservationId is null &&
            port.Readiness == PortTransferReadiness.Ready && port.Recovery == PortRecovery.Clear &&
            port.AccessMode == PortAccessMode.Automatic))
            return "loadport-not-ready";

        var destination = new CarrierLocation(CarrierLocationKind.LoadPort, tool.Port.Value, 1);
        if (FleetModule.Read(view) is not { } fleet || !fleet.Definition.Endpoints.Any(endpoint => endpoint.Location == source) ||
            !fleet.Definition.Endpoints.Any(endpoint => endpoint.Location == destination &&
                endpoint.Port == new E84PortTarget(tool.Equipment, tool.Port)))
            return "transport-endpoint-not-configured";
        return fleet.UnavailableEndpoints.Contains(source) || fleet.UnavailableEndpoints.Contains(destination)
            ? "transport-endpoint-unavailable" : null;
    }
}
