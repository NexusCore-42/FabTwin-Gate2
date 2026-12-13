using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed partial class EquipmentModule
{
    public static string? DispatchRejection(IReadView view, EquipmentId id, LoadPortId portId, string recipe)
    {
        if (Read(view, id) is not { } equipment)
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
        if (ReadJobs(view, id).ControlJobs.Any(job => job.Status is ControlJobStatus.Queued or ControlJobStatus.Running))
            return "equipment-job-active";
        if (IsSpecialBusy(ReadBehavior(view, id)))
            return "equipment-special-run-active";
        if (!equipment.LoadPorts.Any(port => port.Definition.Id == portId && port.ReservationId is null &&
            port.Readiness == PortTransferReadiness.Ready && port.Recovery == PortRecovery.Clear &&
            port.AccessMode == PortAccessMode.Automatic))
            return "loadport-not-ready";
        return null;
    }
}
