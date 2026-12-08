using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;

namespace FabTwin.Cli;

internal sealed class Gate3bDispatchResources(EquipmentModule equipmentModule) : IProductionHost
{
    public bool LinkConfigured(IReadView view) => view.Get(EapModule.StateKey) is not null;

    public void Send(IReadView view, ITransitionDraft draft, EquipmentRequest request, string correlation) =>
        draft.ScheduleAfter(new CommandEnvelope($"mes/{request.RequestId}", EapModule.Send, 1, EapModule.StateKey,
            "mes", view.Now, EventPhase.Domain, CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(request)),
            CorrelationId: correlation), default);

    public ProductionReceipt? ReadReceipt(IReadView view, string requestId)
    {
        var transaction = EapModule.Read(view)?.Transactions.SingleOrDefault(item => item.Request.RequestId == requestId);
        return transaction is null ? null : new(transaction.Request, transaction.State switch
        {
            HostRequestState.Pending => ProductionReceiptState.Pending,
            HostRequestState.Accepted => ProductionReceiptState.Accepted,
            HostRequestState.Rejected => ProductionReceiptState.Rejected,
            HostRequestState.TimedOut => ProductionReceiptState.TimedOut,
            _ => throw new InvalidOperationException("Unknown EAP transaction state.")
        }, transaction.Response);
    }

    public ProductionJobEvidence? ReadJob(IReadView view, EquipmentId equipment, string controlJob, string processJob)
    {
        if (view.Get(EquipmentJobs.Key(equipment)) is not { } encoded)
            return null;
        var ledger = CanonicalJson.Deserialize<EquipmentJobs>(encoded);
        var control = ledger.ControlJobs.SingleOrDefault(job => job.Id == controlJob && job.ProcessJobs.Contains(processJob));
        var process = ledger.ProcessJobs.SingleOrDefault(job => job.Id == processJob && job.ControlId == controlJob);
        return control is null || process is null ? null : new(equipment, control.Id, control.Carrier, control.Status,
            ledger.Revision, new(process.Id, process.Status, process.Carrier, process.RecipeId,
                [.. process.Material.Select(item => item.Wafer)], process.Processed), process.ProcessingRuns ?? [], control.Reason);
    }

    public bool CanUnload(IReadView view, EquipmentId equipment, LoadPortId port, CarrierId carrier) =>
        equipmentModule.CanUnload(view, equipment, port, carrier);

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
