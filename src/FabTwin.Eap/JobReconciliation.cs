using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Eap;

public sealed partial class EapModule
{
    private const string ReconciliationFact = "HostJobReconciliation";
    private const string Deadline = "eap.job-deadline";

    private static void QueryOriginal(EquipmentRequest original, EapState host, IReadView view,
        ITransitionDraft draft, bool completion)
    {
        var jobId = original.Service switch
        {
            EquipmentServices.CreateProcessJob => CanonicalJson.Deserialize<CreateProcessJob>(original.Payload).JobId,
            EquipmentServices.CreateControlJob => CanonicalJson.Deserialize<CreateControlJob>(original.Payload).JobId,
            EquipmentServices.StartControlJob => CanonicalJson.Deserialize<ControlJobRequest>(original.Payload).JobId,
            _ => null
        };
        if (jobId is null)
            return;
        var process = original.Service == EquipmentServices.CreateProcessJob;
        CompletionAttempt? attempt = null;
        var queryId = "reconcile/" + original.RequestId;
        if (completion)
        {
            var prior = host.Recoveries?.LastOrDefault(r => r.OriginalId == original.RequestId && r.Monitor != null);
            if (prior is not null && (prior.Decision != RecoveryDecision.Monitoring || prior.Monitor!.Next != view.Now))
                return;
            var budget = host.Link.CheckBudget ?? DefaultBudget;
            attempt = new((prior?.Monitor?.Number ?? 0) + 1, budget.MaximumAttempts,
                prior?.Monitor?.Until ?? view.Now + budget.Total);
            queryId = FormattableString.Invariant($"check/{original.RequestId}/{attempt.Number}");
        }
        if (host.Transactions.Any(t => t.Request.RequestId == queryId))
            return;
        var query = new EquipmentRequest(queryId, original.Equipment,
            process ? EquipmentServices.ReadProcessJob : EquipmentServices.ReadControlJob,
            process ? Encode(jobId) : Encode(new ControlJobRequest(jobId)));
        Publish(draft, ReconciliationFact, new Reconciliation(original.RequestId, queryId, original.Equipment,
            jobId, RecoveryDecision.QuerySent, view.Now,
            completion ? "Completion evidence overdue." : "Execution unknown after response timeout.")
        {
            Purpose = completion ? ReconciliationPurpose.ConfirmJobCompletion :
                process ? ReconciliationPurpose.ConfirmProcessJobCreation :
                original.Service == EquipmentServices.CreateControlJob ? ReconciliationPurpose.ConfirmControlJobCreation :
                ReconciliationPurpose.ConfirmJobStart,
            Monitor = attempt
        });
        var link = host.Link;
        if (attempt is not null && attempt.Until.Microseconds - view.Now.Microseconds < link.Timeout.Microseconds)
            link = link with { Timeout = new(attempt.Until.Microseconds - view.Now.Microseconds) };
        StageRequest(draft, link, query);
    }

    private static void ResolveQuery(EapState host, EquipmentRequest query, EquipmentResponse? response,
        IReadView view, ITransitionDraft draft)
    {
        if (host.Recoveries?.SingleOrDefault(r => r.QueryId == query.RequestId &&
            r.Decision == RecoveryDecision.QuerySent) is not { } recovery)
            return;
        var original = host.Transactions.Single(t => t.Request.RequestId == recovery.OriginalId).Request;
        var observation = response?.Observation;
        bool confirmed = response is { Accepted: true } && observation?.MessageId == recovery.QueryId &&
            query.Equipment == original.Equipment && Matches(original, observation, host);
        if (recovery.Monitor is { } monitor)
        {
            var job = observation?.Job;
            var superseded = host.Jobs.Any(j => j.Equipment == recovery.Equipment && j.JobId == recovery.JobId &&
                j.Source?.StartedBy == original.RequestId && j.Status == ControlJobStatus.Completed);
            var complete = confirmed && job is { Status: ControlJobStatus.Completed } &&
                !job.ProcessJobs.IsDefaultOrEmpty && job.ProcessJobs.All(p => p.Status == ProcessJobStatus.Completed &&
                !p.Wafers.IsDefaultOrEmpty && p.Wafers.Length == p.Processed.Length &&
                p.Wafers.ToHashSet().SetEquals(p.Processed) && p.ProcessingRuns is { } runs &&
                runs.Distinct(StringComparer.Ordinal).Count() == runs.Length && runs.Length == (p.Batch == true ? 1 : p.Wafers.Length));
            var interval = (host.Link.CheckBudget ?? DefaultBudget).Interval;
            bool retry = !superseded && (response is null || confirmed && job?.Status == ControlJobStatus.Running) &&
                monitor.Number < monitor.Maximum && monitor.Until.Microseconds - view.Now.Microseconds > interval.Microseconds;
            if (retry)
                Queue(draft, query.RequestId, "retry", Deadline, interval, original.RequestId, EventPhase.Availability);
            Publish(draft, ReconciliationFact, recovery with
            {
                At = view.Now, EvidenceVersion = job?.Version,
                Decision = complete ? RecoveryDecision.Reconciled : superseded ? RecoveryDecision.Superseded :
                    retry ? RecoveryDecision.Monitoring : RecoveryDecision.ManualDisposition,
                Reason = complete ? "Terminal job evidence received. MES material verification required." :
                    superseded ? "Completion report already received." : retry ? "Awaiting terminal evidence." :
                    "Completion evidence missing, conflicting or monitoring budget exhausted.",
                Monitor = monitor with { LastState = job?.Status, Next = retry ? view.Now + interval : null }
            });
            return;
        }
        Publish(draft, ReconciliationFact, recovery with
        {
            At = view.Now,
            Decision = confirmed ? RecoveryDecision.Reconciled : RecoveryDecision.ManualDisposition,
            EvidenceVersion = observation?.Job?.Version,
            Reason = confirmed ? "Equipment query confirms original command identity and effect."
                : response?.Reason ?? (response is null ? "Query timed out." : "Missing, stale or conflicting job evidence.")
        });
    }

    private static readonly MonitoringBudget DefaultBudget = new(new(10), 8, new(150));

    private static bool Matches(EquipmentRequest original, EquipmentNotification report, EapState host)
    {
        if (original.Service == EquipmentServices.CreateProcessJob)
        {
            var expected = CanonicalJson.Deserialize<CreateProcessJob>(original.Payload);
            return report.ProcessJob is { Status: ProcessJobStatus.Created } actual &&
                actual.CreatedBy == original.RequestId && actual.JobId == expected.JobId &&
                actual.Carrier == expected.Carrier && actual.RecipeId == expected.RecipeId &&
                actual.Wafers.SequenceEqual(expected.Wafers) && actual.Processed.IsEmpty;
        }
        if (report.Job is not { Source: { } source, Version: > 0 } job || job.Equipment != original.Equipment ||
            host.Jobs.Any(j => j.Equipment == job.Equipment && j.JobId == job.JobId && j.Version > job.Version))
            return false;
        if (original.Service == EquipmentServices.CreateControlJob)
        {
            var expected = CanonicalJson.Deserialize<CreateControlJob>(original.Payload);
            return job.Status == ControlJobStatus.Queued && source.CreatedBy == original.RequestId &&
                job.JobId == expected.JobId && job.Carrier == expected.Carrier &&
                job.ProcessJobs.Select(p => p.JobId).SequenceEqual(expected.ProcessJobs);
        }
        return original.Service == EquipmentServices.StartControlJob && source.StartedBy == original.RequestId &&
            job.JobId == CanonicalJson.Deserialize<ControlJobRequest>(original.Payload).JobId &&
            job.Status is ControlJobStatus.Running or ControlJobStatus.Completed;
    }

    private static void StageRequest(ITransitionDraft draft, EapLink link, EquipmentRequest request)
    {
        Publish(draft, SentFact, new HostTransaction(request, HostRequestState.Pending, null));
        Queue(draft, request.RequestId, "deliver", Deliver, link.Delay, request);
        Queue(draft, request.RequestId, "timeout", Timeout, link.Timeout, request.RequestId, EventPhase.Availability);
    }
}
