using System.Text.Json;
using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;

namespace FabTwin.Cli;

internal sealed class Gate3bDispatchResources : IProductionHost
{
    // The simulation holds immutable JsonElements. Cache exactly one host state for this run.
    private JsonElement? _encoded;
    private EapState? _host;
    private EapState? Observed(IReadView view)
    {
        var encoded = view.Get(EapModule.StateKey);
        if (!Nullable.Equals(encoded, _encoded))
        {
            _host = EapModule.Read(view);
            _encoded = encoded;
        }
        return _host;
    }
    public bool LinkConfigured(IReadView view) => view.Get(EapModule.StateKey) is not null;

    public CarrierObservation? ReadCarrier(IReadView view, EquipmentId equipment, LoadPortId port) =>
        Observed(view)?.Carriers.SingleOrDefault(item => item.Equipment == equipment && item.Port == port);

    public void Send(IReadView view, ITransitionDraft draft, EquipmentRequest request, string correlation) =>
        draft.ScheduleAfter(new CommandEnvelope($"mes/{request.RequestId}", EapModule.Send, 1, EapModule.StateKey,
            "mes", view.Now, EventPhase.Domain, CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(request)),
            CorrelationId: correlation), default);

    public string? CompletionFailure(IReadView view, string requestId) =>
        Observed(view)?.Recoveries?.LastOrDefault(r => r.OriginalId == requestId &&
            r.Purpose == ReconciliationPurpose.ConfirmJobCompletion) is
            { Decision: RecoveryDecision.ManualDisposition } failed ? failed.Reason : null;

    public ProductionReceipt? ReadReceipt(IReadView view, string requestId)
    {
        var host = Observed(view);
        var transaction = host?.Transactions.SingleOrDefault(item => item.Request.RequestId == requestId);
        if (transaction?.State == HostRequestState.TimedOut &&
            host?.Recoveries?.SingleOrDefault(item => item.OriginalId == requestId && item.QueryId == "reconcile/" + requestId) is { } recovery)
            return new(transaction.Request, recovery.Decision switch
            {
                RecoveryDecision.QuerySent => ProductionReceiptState.Pending,
                RecoveryDecision.Reconciled => ProductionReceiptState.Reconciled,
                _ => ProductionReceiptState.TimedOut
            }, null);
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
        var host = Observed(view);
        var control = host?.Jobs.SingleOrDefault(job => job.Equipment == equipment && job.JobId == controlJob);
        var process = control?.ProcessJobs.SingleOrDefault(job => job.JobId == processJob);
        if (control?.Source is null || process is null || host?.ConfirmedJobs?.Any(item =>
            item.Equipment == equipment && item.JobId == controlJob && item.Version == control.Version &&
            item.Receipt.ReceivedAt <= view.Now && item.Receipt.ReceivedAt >= control.Source.ObservedAt) != true)
            return null;
        return new(equipment, control.JobId, control.Carrier, control.Status, control.Version, process,
            process.ProcessingRuns ?? [], control.Reason, control.Source);
    }

    public bool CanUnload(IReadView view, EquipmentId equipment, LoadPortId port, CarrierId carrier) =>
        Observed(view)?.Carriers.Any(item => item.Equipment == equipment && item.Port == port && item.Carrier == carrier &&
            item.AccessAutomatic && !item.AccessGranted && item.Handoff == CarrierHandoffStatus.Ready) == true;

    public string? Rejection(IReadView view, ProductionTool tool, string recipe, CarrierLocation source)
    {
        var host = Observed(view);
        if (host?.Jobs.Any(job => job.Equipment == tool.Equipment &&
            job.Status is ControlJobStatus.Queued or ControlJobStatus.Running) == true)
            return "equipment-job-active";
        return host?.Alarms?.Any(item => item.Alarm.Equipment == tool.Equipment &&
            item.Alarm.Chamber is null && item.Alarm.Active) == true ? "host-equipment-alarm" : null;
    }
}
