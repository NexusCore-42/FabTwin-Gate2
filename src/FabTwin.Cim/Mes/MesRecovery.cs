using System.Collections.Immutable;
using System.Text.Json.Serialization;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Cim.Mes;

public enum CaseStatus { AwaitingDisposition, Verifying, Closed }
public sealed record Disposition(string CaseId, long ExpectedVersion, string Operator, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Action = null);
public enum WaferOutcome { Processed, Unprocessed, Interrupted }
public sealed record WaferAssessment(WaferId Wafer, WaferOutcome Outcome, WaferLocation? ConfirmedLocation, long? Version);
public sealed record RecoveryCase(string Id, string LotId, string VisitId, EquipmentId EquipmentId,
    CarrierId CarrierId, ImmutableArray<WaferId> WaferIds, string? ControlJobId, string? ProcessJobId,
    string? OriginalRequestId, VisitState InterruptedAt, string Reason, string AllowedAction,
    CaseStatus Status = CaseStatus.AwaitingDisposition, long Version = 1, Disposition? Decision = null,
    string? QueryId = null, long? EvidenceVersion = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CustodyVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<WaferAssessment>? Inspection { get; init; }
}

public sealed partial class MesModule
{
    private const string Opened = "RecoveryCaseOpened", Changed = "RecoveryCaseChanged", Closed = "RecoveryCaseClosed";
    private const string CarrierQuery = "QueryOriginalCarrier", Inspect = "MaterialInspection", Terminate = "ControlledTermination";

    private void OpenRecovery(ITransitionDraft draft, ProductionLot lot, OperationVisit visit, string reason,
        IReadView view, MaterialState ledger)
    {
        var carrier = IsCarrierStage(visit.Status);
        var id = CaseId(visit.Id, visit.Status);
        var action = lot.Status != LotState.Held && visit.Status is (VisitState.Processing or VisitState.StartingJob)
            ? "QueryOriginalJob" : "EngineeringReview";
        ImmutableArray<WaferAssessment>? inspection = null;
        if (resources is IProductionHost host && lot.Status != LotState.Held)
        {
            if (carrier && visit.HostRequestId is { } original && host.ReadReceipt(view, original)?.Status == ProductionReceiptState.TimedOut)
                action = CarrierQuery;
            if (visit.Status is VisitState.Processing or VisitState.StartingJob &&
                ObservedJob(visit, view, host) is { } job && IsTerminated(job))
            {
                inspection = Assess(lot, job, ledger);
                action = Inspect;
            }
        }
        Publish(draft, Opened, id, new RecoveryCase(id, visit.LotId, visit.Id, visit.Equipment!.Value,
            lot.Definition.Carrier, lot.Definition.Wafers, visit.ControlJobId, visit.ProcessJobId,
            visit.HostRequestId, visit.Status, reason, action)
        {
            CustodyVersion = carrier ? ledger.FindCarrier(lot.Definition.Carrier)?.Version : null,
            Inspection = inspection
        });
    }

    private static string CaseId(string visit, VisitState stage) => stage is VisitState.Processing or VisitState.StartingJob
        or VisitState.CreatingControlJob or VisitState.CreatingProcessJob ? "recovery/" + visit : $"recovery/{visit}/{stage}";

    private static bool IsCarrierStage(VisitState stage) => stage is VisitState.VerifyingIdentity or VisitState.VerifyingSlots
        or VisitState.EnablingAccess or VisitState.RevokingAccess;

    private static bool IsTerminated(ProductionJobEvidence job) =>
        job.ControlState is ControlJobStatus.Aborted or ControlJobStatus.Failed ||
        job.ProcessJob.Status is ProcessJobStatus.Aborted or ProcessJobStatus.Failed;

    private static ImmutableArray<WaferAssessment> Assess(ProductionLot lot, ProductionJobEvidence job, MaterialState material)
    {
        return [.. lot.Definition.Wafers.Select(id =>
        {
            var current = material.FindWafer(id);
            var status = job.ProcessJob.Processed.Contains(id) ? WaferOutcome.Processed :
                job.ProcessJob.Interrupted?.Contains(id) == true ? WaferOutcome.Interrupted : WaferOutcome.Unprocessed;
            return new WaferAssessment(id, status, current?.Location, current?.Version);
        })];
    }

    private static long? CarrierProof(IProductionHost host, IReadView view, RecoveryCase item, OperationVisit visit,
        ProductionLot lot, MaterialState ledger)
    {
        if (item.QueryId is null || visit.Port is not { } port || item.OriginalRequestId is not { } original ||
            original != $"host/{visit.Id}/{item.InterruptedAt}" || !IsCarrierStage(item.InterruptedAt) ||
            host.ReadReceipt(view, original) is not { Status: ProductionReceiptState.TimedOut } sent ||
            sent.Request.Equipment != item.EquipmentId || sent.Request.Service != ExpectedService(item.InterruptedAt) ||
            host.ReadReceipt(view, item.QueryId) is not { Status: ProductionReceiptState.Accepted } result ||
            result.Request.Service != EquipmentServices.ReadCarrier || result.Request.Equipment != item.EquipmentId ||
            result.Response?.Observation is not { Carrier: { } evidence } reply || reply.MessageId != item.QueryId ||
            evidence.Handoff != CarrierHandoffStatus.Ready || evidence.SourceStateVersion is not > 0 ||
            evidence.ObservedAt > view.Now || evidence.AccessGranted != (item.InterruptedAt == VisitState.EnablingAccess) ||
            CarrierObservationError(visit with { Status = item.InterruptedAt }, lot, evidence) is not null ||
            host.ReadCarrier(view, item.EquipmentId, port) is not { } latest ||
            latest.SourceStateVersion != evidence.SourceStateVersion ||
            ledger.FindCarrier(item.CarrierId) is not { } carrier || carrier.Version != item.CustodyVersion ||
            carrier.Location != ToolSlot(visit) || ledger.CarrierReservations.Any(r => r.Carrier == item.CarrierId) ||
            ledger.WaferReservations.Any(r => item.WaferIds.Contains(r.Wafer)) || lot.Manifest is not { Valid: true } manifest ||
            ledger.ReadSlotMap(item.CarrierId) is not { } slots || evidence.SlotMap is not { } reported ||
            reported.Carrier != item.CarrierId || !reported.Occupied.SequenceEqual(slots.Occupied) ||
            !slots.Occupied.SequenceEqual(manifest.Assignments.OrderBy(s => s.Slot)))
            return null;
        return evidence.SourceStateVersion;
    }

    private CommandEnvelope? ProposeRecovery(MesState state, IReadView view)
    {
        if (resources is not IProductionHost host || state.RecoveryCases is not { } cases) return null;
        foreach (var item in cases)
            if (item.Status == CaseStatus.Verifying &&
                host.ReadReceipt(view, item.QueryId!) is { Status: not ProductionReceiptState.Pending })
                return new($"verify/{item.QueryId}", MesCommands.Verify, 1, StateKey, "mes", view.Now,
                    EventPhase.Domain, Encode(item.Decision), CorrelationId: item.VisitId);
        return null;
    }

    private void Recover(CommandEnvelope command, MesState state, IReadView view, ITransitionDraft draft)
    {
        var decision = CanonicalJson.Deserialize<Disposition>(command.Payload);
        if (resources is not IProductionHost host ||
            state.RecoveryCases?.SingleOrDefault(c => c.Id == decision.CaseId) is not { } item ||
            item.AllowedAction is not ("QueryOriginalJob" or CarrierQuery or Inspect or Terminate) ||
            item.AllowedAction != CarrierQuery && item.ControlJobId is null ||
            state.Visits.Single(v => v.Id == item.VisitId) is not { Status: VisitState.Held } visit ||
            state.Lots.Single(l => l.Definition.Id == item.LotId) is not { Status: LotState.Held } lot)
        {
            draft.Reject("Recovery requires an eligible held visit.");
            return;
        }
        if (command.Type == MesCommands.Authorize)
        {
            if (item.Status != CaseStatus.AwaitingDisposition || decision.ExpectedVersion != item.Version ||
                decision.Action is not null && decision.Action != item.AllowedAction ||
                command.ExpectedVersion is { } expected && expected != item.Version ||
                string.IsNullOrWhiteSpace(decision.Operator) || string.IsNullOrWhiteSpace(decision.Reason))
            {
                draft.Reject("Stale or incomplete recovery authorization.");
                return;
            }
            if (item.AllowedAction is Inspect or Terminate)
            {
                if (decision.Action != item.AllowedAction || ObservedJob(visit, view, host) is not { } terminal ||
                    !IsTerminated(terminal) || terminal.Carrier != item.CarrierId || terminal.ProcessJob.Carrier != item.CarrierId ||
                    !SameMembers(item.WaferIds, terminal.ProcessJob.Wafers))
                {
                    draft.Reject("Engineering review requires an explicit action and a confirmed terminal job.");
                    return;
                }
                var materialState = material.Read(view);
                var assessment = Assess(lot, terminal, materialState);
                bool ending = item.AllowedAction == Terminate;
                var confirmed = assessment.All(w => w.ConfirmedLocation != null) &&
                    !materialState.WaferReservations.Any(r => item.WaferIds.Contains(r.Wafer));
                if (ending && (!confirmed || item.Inspection is not { } prior || !assessment.SequenceEqual(prior) ||
                    terminal.Version != item.EvidenceVersion))
                {
                    draft.Reject("Termination requires the same confirmed wafer positions as the inspection.");
                    return;
                }
                Publish(draft, ending ? Closed : Changed, item.Id, item with
                {
                    Status = ending ? CaseStatus.Closed : CaseStatus.AwaitingDisposition,
                    Version = item.Version + 1, Decision = decision, Inspection = assessment,
                    AllowedAction = confirmed ? Terminate : Inspect, EvidenceVersion = terminal.Version,
                    Reason = ending ? "Controlled termination without rework or outbound release." :
                        confirmed ? "Material inspection complete. Engineering termination decision required." :
                        "Material movement or unconfirmed positions require another inspection."
                });
                return;
            }
            var query = FormattableString.Invariant($"disposition/{item.Id}/{item.Version}");
            Publish(draft, Changed, item.Id, item with { Version = item.Version + 1, Decision = decision,
                Status = CaseStatus.Verifying, QueryId = query });
            host.Send(view, draft, item.AllowedAction == CarrierQuery
                ? new(query, item.EquipmentId, EquipmentServices.ReadCarrier, Encode(new CarrierPortQuery(visit.Port!.Value)))
                : new(query, item.EquipmentId, EquipmentServices.ReadControlJob, Encode(new ControlJobRequest(item.ControlJobId!))), visit.Id);
            return;
        }
        if (command.CausationId is null || item.Status != CaseStatus.Verifying || decision != item.Decision ||
            host.ReadReceipt(view, item.QueryId!) is not { Status: not ProductionReceiptState.Pending } receipt)
        {
            draft.Reject("Recovery verification requires a terminal response to this approval.");
            return;
        }
        var ledger = material.Read(view);
        if (item.AllowedAction == CarrierQuery)
        {
            var version = CarrierProof(host, view, item, visit, lot, ledger);
            Publish(draft, version.HasValue ? Closed : Changed, item.Id, item with
            {
                Version = item.Version + 1, EvidenceVersion = version,
                Status = version.HasValue ? CaseStatus.Closed : CaseStatus.AwaitingDisposition,
                Reason = version.HasValue ? "Original carrier operation confirmed by readback." :
                    "Carrier association, verification, access or material evidence missing or stale."
            });
            return;
        }
        var job = ObservedJob(visit, view, host);
        if (job != null && IsTerminated(job))
        {
            Publish(draft, Changed, item.Id, item with
            {
                Version = item.Version + 1, Status = CaseStatus.AwaitingDisposition, AllowedAction = Inspect,
                Reason = "Terminal job confirmed. Engineering review and material inspection required.",
                Inspection = Assess(lot, job, ledger)
            });
            return;
        }
        var ok = receipt.Status == ProductionReceiptState.Accepted && receipt.Request.Equipment == item.EquipmentId &&
            receipt.Request.Service == EquipmentServices.ReadControlJob && receipt.Response?.Observation is { } observation &&
            observation.MessageId == item.QueryId && observation.Job is { Status: ControlJobStatus.Completed } answer &&
            answer.JobId == item.ControlJobId && answer.Equipment == item.EquipmentId && job?.Version == answer.Version &&
            JobError(state, lot, visit, job) is null && HasAllWafers(lot, ledger) &&
            ledger.FindCarrier(item.CarrierId)?.Location == ToolSlot(visit);
        Publish(draft, ok ? Closed : Changed, item.Id, item with { Version = item.Version + 1,
            Status = ok ? CaseStatus.Closed : CaseStatus.AwaitingDisposition, EvidenceVersion = ok ? job!.Version : null,
            Reason = ok ? "Original completion and carrier membership verified." : "Readback did not prove safe completion." });
    }

    private static MesState ApplyRecovery(Fact fact, MesState state)
    {
        var item = CanonicalJson.Deserialize<RecoveryCase>(fact.Payload);
        var cases = state.RecoveryCases ?? [];
        var old = cases.SingleOrDefault(c => c.Id == item.Id);
        var visit = state.Visits.Single(v => v.Id == item.VisitId);
        var lot = state.Lots.Single(l => l.Definition.Id == item.LotId);
        if (item.Id != fact.Subject || item.Id != CaseId(visit.Id, item.InterruptedAt) || lot.CurrentVisitId != visit.Id ||
            visit.Status != VisitState.Held || lot.Status != LotState.Held || item.EquipmentId != visit.Equipment ||
            item.CarrierId != lot.Definition.Carrier || !SameMembers(lot.Definition.Wafers, item.WaferIds) ||
            item.ControlJobId != visit.ControlJobId || item.ProcessJobId != visit.ProcessJobId ||
            item.OriginalRequestId != visit.HostRequestId || item.Version != (old?.Version ?? 0) + 1 ||
            old != null && (old.InterruptedAt != item.InterruptedAt || old.CustodyVersion != item.CustodyVersion) ||
            !(fact.Type switch
            {
                Opened => old is null && item.Status == CaseStatus.AwaitingDisposition &&
                    item.Decision is null && item.QueryId is null && item.EvidenceVersion is null &&
                    item.Reason == visit.Reason && (item.AllowedAction == "EngineeringReview" ||
                    item.AllowedAction == CarrierQuery && IsCarrierStage(item.InterruptedAt) && item.CustodyVersion != null ||
                    item.AllowedAction is "QueryOriginalJob" or Inspect && item.InterruptedAt is VisitState.StartingJob or VisitState.Processing),
                Changed when old?.AllowedAction == Inspect => ValidInspection(old, item) &&
                    item.Status == CaseStatus.AwaitingDisposition && item.AllowedAction is Inspect or Terminate,
                Closed when old?.AllowedAction == Terminate => ValidInspection(old, item) &&
                    item.Status == CaseStatus.Closed && item.AllowedAction == Terminate && item.EvidenceVersion == old.EvidenceVersion &&
                    old.Inspection is { } assessment && item.Inspection!.Value.SequenceEqual(assessment),
                Changed when old?.Status == CaseStatus.AwaitingDisposition => item.Status == CaseStatus.Verifying &&
                    old.AllowedAction is "QueryOriginalJob" or CarrierQuery && old.AllowedAction == item.AllowedAction &&
                    item.Decision?.ExpectedVersion == old.Version && item.Decision.CaseId == old.Id &&
                    !string.IsNullOrWhiteSpace(item.Decision.Operator) && !string.IsNullOrWhiteSpace(item.Decision.Reason) &&
                    item.QueryId == FormattableString.Invariant($"disposition/{old.Id}/{old.Version}") && item.EvidenceVersion is null,
                Changed => old?.Status == CaseStatus.Verifying && item.Status == CaseStatus.AwaitingDisposition &&
                    (old.AllowedAction == item.AllowedAction || old.AllowedAction == "QueryOriginalJob" && item.AllowedAction == Inspect) &&
                    old.QueryId == item.QueryId && old.Decision == item.Decision && item.EvidenceVersion is null,
                Closed => old?.Status == CaseStatus.Verifying && item.Status == CaseStatus.Closed &&
                    old.AllowedAction == item.AllowedAction &&
                    item.EvidenceVersion > 0 && old.QueryId == item.QueryId && old.Decision == item.Decision,
                _ => false
            }))
            throw new InvalidDataException("Invalid recovery ownership or transition.");
        state = state with { RecoveryCases = old is null ? cases.Add(item) : cases.Replace(old, item) };
        if (fact.Type != Closed) return state;
        if (item.AllowedAction == Terminate)
            return state with
            {
                Lots = state.Lots.Replace(lot, lot with { Status = LotState.Failed, FinishedAt = fact.OccurredAt, Version = lot.Version + 1 }),
                Visits = state.Visits.Replace(visit, visit with { Status = VisitState.Failed, FinishedAt = fact.OccurredAt, Version = visit.Version + 1 })
            };
        // Resume at the existing verification barrier. Never manufacture a settlement or a new Start.
        return state with
        {
            Lots = state.Lots.Replace(lot, lot with { Status = LotState.InProduction, Reason = null, Version = lot.Version + 1 }),
            Visits = state.Visits.Replace(visit, visit with { Status = item.AllowedAction == CarrierQuery ?
                item.InterruptedAt : VisitState.Processing, Reason = null, Version = visit.Version + 1 })
        };
    }

    private static bool ValidInspection(RecoveryCase old, RecoveryCase item) =>
        old.Status == CaseStatus.AwaitingDisposition && item.Decision is { } decision && decision.CaseId == old.Id &&
        decision.ExpectedVersion == old.Version && decision.Action == old.AllowedAction &&
        !string.IsNullOrWhiteSpace(decision.Operator) && !string.IsNullOrWhiteSpace(decision.Reason) &&
        item.EvidenceVersion > 0 && item.Inspection is { } inspection &&
        item.WaferIds.SequenceEqual(inspection.Select(w => w.Wafer));
}
