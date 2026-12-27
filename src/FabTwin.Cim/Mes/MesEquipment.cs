using System.Collections.Immutable;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Cim.Mes;

public enum ProductionReceiptState { Pending, Accepted, Rejected, TimedOut, Reconciled }
public sealed record ProductionReceipt(EquipmentRequest Request, ProductionReceiptState Status, EquipmentResponse? Response);
public sealed record ProductionJobEvidence(EquipmentId Equipment, string ControlJobId, CarrierId Carrier, ControlJobStatus ControlState,
    long Version, ProcessJobObservation ProcessJob, ImmutableArray<string> Runs, string? Failure, JobSource? Source = null);

public interface IProductionHost : IDispatchResources
{
    bool LinkConfigured(IReadView view);
    void Send(IReadView view, ITransitionDraft draft, EquipmentRequest request, string correlation);
    ProductionReceipt? ReadReceipt(IReadView view, string requestId);
    string? CompletionFailure(IReadView view, string requestId) => null;
    CarrierObservation? ReadCarrier(IReadView view, EquipmentId equipment, LoadPortId port) => null;
    ProductionJobEvidence? ReadJob(IReadView view, EquipmentId equipment, string controlJob, string processJob);
    bool CanUnload(IReadView view, EquipmentId equipment, LoadPortId port, CarrierId carrier);
}

public sealed partial class MesModule
{
    private VisitTicket? NextEquipment(OperationVisit visit, ProductionLot lot, MesState state, MaterialState ledger, McsState orders, IReadView view)
    {
        if (resources is not IProductionHost host || !host.LinkConfigured(view) ||
            visit.Status is VisitState.Claimed or VisitState.AwaitingInbound)
            return null;
        if (visit.Status == VisitState.AwaitingOutbound)
        {
            var order = orders.Orders.SingleOrDefault(item => item.OrderId == visit.OutboundOrderId);
            if (order is null || order.Status is TransportOrderStatus.Cancelled or TransportOrderStatus.Failed)
                return Hold("Outbound transport was rejected, cancelled or failed.");
            if (order.Status != TransportOrderStatus.Completed)
                return null;
            if (!ValidDelivery(visit, lot, ledger, order, lot.Home) || !HasAllWafers(lot, ledger) ||
                ObservedJob(visit, view, host) is not { } finished || JobError(state, lot, visit, finished) is not null)
                return Hold("Cannot settle the visit without the completed device job and actual delivery of all wafers.");
            return Step(VisitAction.Settle);
        }

        if (lot.Status == LotState.Held && visit.Status is VisitState.Arrived or VisitState.VerifyingIdentity or
            VisitState.VerifyingSlots or VisitState.EnablingAccess or VisitState.CreatingProcessJob or VisitState.CreatingControlJob)
            return null;
        if (ledger.FindCarrier(lot.Definition.Carrier)?.Location != ToolSlot(visit))
            return Hold("The selected tool port no longer has the carrier.");

        if (visit.Status == VisitState.Arrived)
            return HasAllWafers(lot, ledger) ? Step(VisitAction.StepHost) : Hold("The carrier slot map does not match the lot.");
        if (visit.Status == VisitState.ReadyToUnload)
        {
            if (!HasAllWafers(lot, ledger))
                return Hold("A processed wafer has not returned to the lot's carrier.");
            return host.CanUnload(view, visit.Equipment!.Value, visit.Port!.Value, lot.Definition.Carrier)
                ? Step(VisitAction.BeginOutbound) : null;
        }
        if (visit.Status == VisitState.Processing)
        {
            if (visit.HostRequestId is { } id && host.CompletionFailure(view, id) is { } reason &&
                state.RecoveryCases?.Any(c => c.VisitId == visit.Id && c.Status == CaseStatus.Closed &&
                    c.AllowedAction == "QueryOriginalJob") != true)
                return Hold(reason);
            if (ObservedJob(visit, view, host) is not { } job)
                return null;
            if (job.ControlState is ControlJobStatus.Failed or ControlJobStatus.Aborted ||
                job.ProcessJob.Status is ProcessJobStatus.Failed or ProcessJobStatus.Aborted)
                return Hold(job.Failure ?? "The device job terminated without complete processing.");
            if (job.ControlState != ControlJobStatus.Completed)
                return null;
            var problem = JobError(state, lot, visit, job);
            return problem is not null ? Hold(problem) : HasAllWafers(lot, ledger)
                ? Step(VisitAction.StepHost) : Hold("The completed device job did not restore the lot's wafer membership.");
        }

        if (visit.HostRequestId is null || host.ReadReceipt(view, visit.HostRequestId) is not { } receipt)
            return Hold("The EAP request could not be established.");
        if (receipt.Status == ProductionReceiptState.Pending)
            return null;
        if (receipt.Status == ProductionReceiptState.TimedOut && IsCarrierStage(visit.Status) &&
            state.RecoveryCases?.LastOrDefault(c => c.VisitId == visit.Id && c.InterruptedAt == visit.Status &&
                c.Status == CaseStatus.Closed && c.AllowedAction == CarrierQuery) is { } proof)
            return CarrierProof(host, view, proof, visit, lot, ledger) == proof.EvidenceVersion && proof.EvidenceVersion > 0
                ? Step(VisitAction.StepHost) : Hold("The carrier readback became stale before the visit could advance.");
        if (receipt.Status == ProductionReceiptState.Reconciled && receipt.Request.Equipment == visit.Equipment &&
            receipt.Request.Service == ExpectedService(visit.Status) && receipt.Request.RequestId == visit.HostRequestId &&
            visit.Status is VisitState.CreatingProcessJob or VisitState.CreatingControlJob or VisitState.StartingJob)
            return Step(VisitAction.StepHost);
        if (receipt.Status != ProductionReceiptState.Accepted || receipt.Request.Equipment != visit.Equipment ||
            receipt.Request.Service != ExpectedService(visit.Status) || receipt.Response is not { Accepted: true } response ||
            response.RequestId != visit.HostRequestId)
            return Hold(receipt.Response?.Reason ?? "The EAP request was rejected or timed out.");
        if (CarrierObservationError(visit, lot, response.Observation?.Carrier) is { } evidenceError)
            return Hold(evidenceError);
        return Step(VisitAction.StepHost);

        VisitTicket Step(VisitAction action) => new(visit.Id, visit.Version, action);
        VisitTicket Hold(string failure) => new(visit.Id, visit.Version, VisitAction.Hold, failure);
    }

    private void AdvanceEquipment(MesState state, ProductionLot lot, OperationVisit visit, VisitAction action,
        ProductionTransportSettings timing, MaterialState ledger, McsState orders, IReadView view, ITransitionDraft draft)
    {
        var host = (IProductionHost)resources!;
        var equipment = visit.Equipment!.Value;
        var port = visit.Port!.Value;
        var carrier = lot.Definition.Carrier;
        var operation = RouteFor(state, lot.Definition)!.Operations[visit.Index];
        if (action == VisitAction.BeginOutbound)
        {
            var last = visit.Index == RouteFor(state, lot.Definition)!.Operations.Length - 1;
            var outbound = StartTransport(visit, lot, timing, ToolSlot(visit), lot.Home,
                last ? TransportPurpose.FinalStorage : TransportPurpose.StagingReturn, "/out", view, draft);
            ChangeVisit(draft, visit with { Status = VisitState.AwaitingOutbound, OutboundOrderId = outbound.OrderId,
                TransportHistory = visit.TransportHistory.Add(outbound) });
            return;
        }
        if (action == VisitAction.Settle)
        {
            var order = orders.Orders.Single(item => item.OrderId == visit.OutboundOrderId);
            var job = ObservedJob(visit, view, host)!;
            var proof = new VisitCompletion(visit.Id, job.Equipment, job.Carrier, job.ProcessJob.RecipeId,
                job.ProcessJob.JobId, job.ControlJobId, order.OrderId, order.ExecutionId!, job.Version, order.Version, lot.Home,
                job.ProcessJob.Processed, job.Runs);
            Settle(state, lot, visit with { TransportHistory = RecordDelivery(visit, order) }, proof, view, draft);
            return;
        }

        switch (visit.Status)
        {
            case VisitState.Arrived:
                Send(VisitState.VerifyingIdentity, EquipmentServices.VerifyCarrier, new VerifyCarrierId(port, carrier));
                break;
            case VisitState.VerifyingIdentity:
                if (lot.Manifest is not { Valid: true } manifest || manifest.Carrier != carrier || manifest.LotId != lot.Definition.Id)
                {
                    draft.Reject("A valid frozen MES carrier manifest is required.");
                    return;
                }
                Send(VisitState.VerifyingSlots, EquipmentServices.VerifySlots,
                    new VerifySlotMap(port, [.. manifest.Assignments.Select(item => item.Slot)])
                    { ExpectedIdentities = manifest.Assignments });
                break;
            case VisitState.VerifyingSlots:
                Send(VisitState.EnablingAccess, EquipmentServices.CarrierAccess, new SetCarrierAccess(port, true));
                break;
            case VisitState.EnablingAccess:
                string processId = $"pj/{visit.Id}";
                Send(VisitState.CreatingProcessJob, EquipmentServices.CreateProcessJob,
                    new CreateProcessJob(processId, carrier, operation.RecipeId, lot.Definition.Wafers), visit with { ProcessJobId = processId });
                break;
            case VisitState.CreatingProcessJob:
                string controlId = $"cj/{visit.Id}";
                Send(VisitState.CreatingControlJob, EquipmentServices.CreateControlJob,
                    new CreateControlJob(controlId, carrier, [visit.ProcessJobId!]), visit with { ControlJobId = controlId });
                break;
            case VisitState.CreatingControlJob:
                Send(VisitState.StartingJob, EquipmentServices.StartControlJob, new ControlJobRequest(visit.ControlJobId!));
                break;
            case VisitState.StartingJob:
                ChangeVisit(draft, visit with { Status = VisitState.Processing });
                break;
            case VisitState.Processing:
                Send(VisitState.RevokingAccess, EquipmentServices.CarrierAccess, new SetCarrierAccess(port, false));
                break;
            case VisitState.RevokingAccess:
                ChangeVisit(draft, visit with { Status = VisitState.ReadyToUnload });
                break;
        }

        void Send<T>(VisitState next, string service, T payload, OperationVisit? updated = null)
        {
            string requestId = $"host/{visit.Id}/{next}";
            host.Send(view, draft, new EquipmentRequest(requestId, equipment, service, Encode(payload)), visit.Id);
            ChangeVisit(draft, (updated ?? visit) with { Status = next, HostRequestId = requestId });
        }
    }

    private static ProductionJobEvidence? ObservedJob(OperationVisit visit, IReadView view, IProductionHost host) =>
        visit.Equipment is { } equipment && visit.ControlJobId is { } control && visit.ProcessJobId is { } process
            ? host.ReadJob(view, equipment, control, process) : null;

    private static string? JobError(MesState state, ProductionLot lot, OperationVisit visit, ProductionJobEvidence job)
    {
        var recipe = RouteFor(state, lot.Definition)!.Operations[visit.Index].RecipeId;
        var process = job.ProcessJob;
        if (job.ControlState != ControlJobStatus.Completed || process.Status != ProcessJobStatus.Completed ||
            job.Equipment != visit.Equipment || job.Carrier != lot.Definition.Carrier || process.Carrier != lot.Definition.Carrier ||
            job.ControlJobId != visit.ControlJobId || process.JobId != visit.ProcessJobId || process.RecipeId != recipe ||
            job.Version <= 0 || job.Failure is not null || !SameMembers(lot.Definition.Wafers, process.Wafers) ||
            process.CreatedBy != $"host/{visit.Id}/{VisitState.CreatingProcessJob}" ||
            job.Source?.CreatedBy != $"host/{visit.Id}/{VisitState.CreatingControlJob}" ||
            job.Source.StartedBy != $"host/{visit.Id}/{VisitState.StartingJob}" ||
            job.Runs.Length != (state.Scheduling?.Capabilities.Any(c => c.Tool == visit.Equipment?.Value && c.Recipe == recipe && c.Maximum > 1) == true ? 1 : lot.Definition.Wafers.Length) ||
            !SameMembers(lot.Definition.Wafers, process.Processed) || job.Runs.IsDefaultOrEmpty ||
            job.Runs.Distinct(StringComparer.Ordinal).Count() != job.Runs.Length)
            return "Device job completion does not identify all required wafers and the selected recipe.";
        return null;
    }

    private static bool HasAllWafers(ProductionLot lot, MaterialState ledger) =>
        ledger.ReadSlotMap(lot.Definition.Carrier) is { } slots &&
        SameMembers(lot.Definition.Wafers, [.. slots.Occupied.Select(item => item.Wafer)]);

    private static bool SameMembers(ImmutableArray<WaferId> expected, ImmutableArray<WaferId> observed) =>
        !observed.IsDefault && observed.Length == expected.Length && expected.ToHashSet().SetEquals(observed);

    private static string? ExpectedService(VisitState status) => status switch
    {
        VisitState.VerifyingIdentity => EquipmentServices.VerifyCarrier,
        VisitState.VerifyingSlots => EquipmentServices.VerifySlots,
        VisitState.EnablingAccess or VisitState.RevokingAccess => EquipmentServices.CarrierAccess,
        VisitState.CreatingProcessJob => EquipmentServices.CreateProcessJob,
        VisitState.CreatingControlJob => EquipmentServices.CreateControlJob,
        VisitState.StartingJob => EquipmentServices.StartControlJob,
        _ => null
    };

    private static string? CarrierObservationError(OperationVisit visit, ProductionLot lot, CarrierObservation? observation)
    {
        if (visit.Status is not (VisitState.VerifyingIdentity or VisitState.VerifyingSlots or VisitState.EnablingAccess or VisitState.RevokingAccess))
            return null;
        if (observation is null || observation.Equipment != visit.Equipment || observation.Port != visit.Port ||
            observation.Carrier != lot.Definition.Carrier || !observation.CarrierVerified ||
            (visit.Status != VisitState.VerifyingIdentity && !observation.SlotMapVerified) ||
            (visit.Status == VisitState.EnablingAccess && !observation.AccessGranted) ||
            (visit.Status == VisitState.RevokingAccess && observation.AccessGranted))
            return "The EAP carrier observation does not confirm the requested verification or access transition.";
        if (visit.Status == VisitState.VerifyingSlots && (observation.SlotMap is not { } slots ||
            !SameMembers(lot.Definition.Wafers, [.. slots.Occupied.Select(item => item.Wafer)])))
            return "Reported slot map does not match the lot membership.";
        return null;
    }
}
