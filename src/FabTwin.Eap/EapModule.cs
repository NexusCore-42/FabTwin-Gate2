using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Eap;

public sealed partial class EapModule(IEquipmentCommunicationEndpoint equipment) : ICommandHandler, IStateReducer
{
    public const string StateKey = "eap/host";
    public const string Configure = "eap.configure";
    public const string Send = "eap.send";
    internal const string Deliver = "eap.deliver";
    internal const string Receive = "eap.receive";
    internal const string Timeout = "eap.timeout";
    internal const string Report = "eap.report";
    private const string ConfiguredFact = "HostConfigured";
    private const string SentFact = "HostRequestSent";
    private const string ResponseFact = "HostResponseReceived";
    private const string TimeoutFact = "HostRequestTimedOut";
    private const string ReportFact = "HostReportReceived";

    public IReadOnlyDictionary<string, ICommandHandler> Handlers =>
        new[] { Configure, Send, Deliver, Receive, Timeout, Report, Deadline, ArmFault }
            .ToImmutableDictionary(key => key, _ => (ICommandHandler)this, StringComparer.Ordinal);

    public static EapState? Read(IReadView view) => view.Get(StateKey) is { } value
        ? CanonicalJson.Deserialize<EapState>(value) : null;

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var state = Read(view);
        if (command.Type == Configure)
        {
            var link = CanonicalJson.Deserialize<EapLink>(command.Payload);
            if (state is not null || link.Timeout.Microseconds == 0 ||
                link.CheckBudget is { } budget && (budget.MaximumAttempts < 1 ||
                    budget.Interval.Microseconds < 1 || budget.Total.Microseconds < 1))
                draft.Reject("A single host link with a positive timeout is required.");
            else
                Publish(draft, ConfiguredFact, link);
            return;
        }
        if (state is null)
        {
            draft.Reject("The host link is not configured.");
            return;
        }

        if (command.Type == ArmFault)
        {
            SetFault(state, CanonicalJson.Deserialize<LiveLinkFault>(command.Payload), draft);
            return;
        }
        if (command.Type == Send)
        {
            var request = CanonicalJson.Deserialize<EquipmentRequest>(command.Payload);
            if (string.IsNullOrWhiteSpace(request.RequestId) || string.IsNullOrWhiteSpace(request.Equipment.Value) ||
                string.IsNullOrWhiteSpace(request.Service) || state.Transactions.Any(item => item.Request.RequestId == request.RequestId))
            {
                draft.Reject("Invalid or duplicate host request.");
                return;
            }
            StageRequest(draft, state.Link, request);
            if (request.Service == EquipmentServices.StartControlJob)
            {
                // Legacy report-only loss scenarios explicitly opted into a 150 µs escalation.
                // Unrelated faults (including an empty profile) must not start a watchdog.
                var deadline = state.Link.FirstCheck;
                if (deadline is null && state.Link.Faults?.DropCompletionFor is { } target &&
                    request.Payload.TryGetProperty("jobId", out var jobId) && jobId.ValueKind == JsonValueKind.String &&
                    jobId.GetString() == target)
                    deadline = new SimDuration(150);
                if (deadline is { } delay)
                    Queue(draft, request.RequestId, "deadline", Deadline, delay, request.RequestId, EventPhase.Availability);
            }
            return;
        }
        if (command.CausationId is null)
        {
            draft.Reject("Only the simulated link may deliver network messages.");
            return;
        }

        switch (command.Type)
        {
            case Deliver:
                var delivered = CanonicalJson.Deserialize<EquipmentRequest>(command.Payload);
                var perturbation = MatchFault(state.PendingFault, delivered, draft);
                delivered = delivered with { ReaderFault = perturbation?.Mode switch
                {
                    "carrierMismatch" => ReaderDisturbance.IdMismatch,
                    "carrierReadFailure" => ReaderDisturbance.Failed,
                    "unknownObservation" => ReaderDisturbance.Unknown,
                    "slotMismatch" => ReaderDisturbance.SlotMismatch,
                    _ => null
                }};
                var reply = equipment.Exchange(delivered, view, draft);
                if (reply.RequestId != delivered.RequestId)
                    throw new InvalidOperationException("Equipment response identity does not match the request.");
                var faults = state.Link.Faults;
                if (state.Link.DropResponseFor == delivered.RequestId || perturbation?.Mode is "dropResponse" or "queryTimeout" ||
                    (faults?.DropQueryResponses == true && IsReadback(delivered.Service)))
                    return;
                var delay = faults?.DelayResponseFor == delivered.RequestId ? faults.ResponseDelay ?? state.Link.Delay : state.Link.Delay;
                if (perturbation?.Mode == "delayResponse")
                    delay = new SimDuration(perturbation.DelayUs);
                Queue(draft, reply.RequestId, "response", Receive, delay, reply);
                if (state.Link.DuplicateMessages || perturbation?.Mode == "duplicate")
                    Queue(draft, reply.RequestId, "response-duplicate", Receive, state.Link.Delay, reply);
                break;
            case Receive:
                var response = CanonicalJson.Deserialize<EquipmentResponse>(command.Payload);
                if (FindPending(state, response.RequestId) is not { } pending)
                    return;
                draft.Cancel(CommandId(response.RequestId, "timeout"));
                var outcome = response.Accepted ? HostRequestState.Accepted : HostRequestState.Rejected;
                Publish(draft, ResponseFact, pending with { State = outcome, Response = response });
                ResolveQuery(state, pending.Request, response, view, draft);
                break;
            case Timeout:
                if (FindPending(state, CanonicalJson.Deserialize<string>(command.Payload)) is { } timedOut)
                {
                    Publish(draft, TimeoutFact, timedOut with { State = HostRequestState.TimedOut });
                    ResolveQuery(state, timedOut.Request, null, view, draft);
                    if (timedOut.Request.Service is EquipmentServices.CreateProcessJob or EquipmentServices.CreateControlJob or
                        EquipmentServices.StartControlJob)
                        QueryOriginal(timedOut.Request, state, view, draft, false);
                }
                break;
            case Deadline:
                var startId = CanonicalJson.Deserialize<string>(command.Payload);
                if (state.Transactions.SingleOrDefault(t => t.Request.RequestId == startId) is
                    { State: not HostRequestState.Rejected } start &&
                    !state.Jobs.Any(job => job.Source?.StartedBy == startId && job.Status != ControlJobStatus.Running))
                {
                    if (state.Link.FirstCheck is null)
                        Publish(draft, "CompletionEvidenceExpired", new Reconciliation(startId, "expiry/" + startId,
                            start.Request.Equipment, CanonicalJson.Deserialize<ControlJobRequest>(start.Request.Payload).JobId,
                            RecoveryDecision.ManualDisposition, view.Now, "Completion report overdue and automatic queries disabled.")
                            { Purpose = ReconciliationPurpose.ConfirmJobCompletion });
                    else
                        QueryOriginal(start.Request, state, view, draft, true);
                }
                break;
            case Report:
                var notification = CanonicalJson.Deserialize<EquipmentNotification>(command.Payload);
                if (!state.ReportsSeen.Contains(notification.MessageId))
                    Publish(draft, ReportFact, notification);
                break;
            default:
                draft.Reject("Unsupported simulated link command.");
                break;
        }
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (fact.Module != "eap")
            return state;
        EapState host;
        if (fact.Type == ConfiguredFact && state.Get(StateKey) is null)
            host = new(CanonicalJson.Deserialize<EapLink>(fact.Payload), [], [], [], [], []);
        else
        {
            host = state.Get(StateKey) is { } current ? CanonicalJson.Deserialize<EapState>(current) :
                throw new InvalidDataException("Host must be configured before applying link events.");
            switch (fact.Type)
            {
                case ArmedFact or ClearedFact or TriggeredFact:
                    host = ApplyFault(host, fact);
                    break;
                case SentFact:
                    host = host with { Transactions = host.Transactions.Add(CanonicalJson.Deserialize<HostTransaction>(fact.Payload)) };
                    break;
                case "CompletionEvidenceExpired":
                case ReconciliationFact:
                    var recovery = CanonicalJson.Deserialize<Reconciliation>(fact.Payload);
                    var recoveries = host.Recoveries ?? [];
                    var prior = recoveries.SingleOrDefault(r => r.QueryId == recovery.QueryId);
                    if (prior is null ? recovery.Decision != (fact.Type == "CompletionEvidenceExpired" ?
                            RecoveryDecision.ManualDisposition : RecoveryDecision.QuerySent) :
                        prior.Purpose != recovery.Purpose || prior.Monitor?.Number != recovery.Monitor?.Number ||
                        prior.Decision != RecoveryDecision.QuerySent || recovery.Decision == RecoveryDecision.QuerySent ||
                        prior.OriginalId != recovery.OriginalId || prior.JobId != recovery.JobId || prior.Equipment != recovery.Equipment)
                        throw new InvalidDataException("Invalid job reconciliation transition.");
                    host = host with { Recoveries = prior is null ? recoveries.Add(recovery) : recoveries.Replace(prior, recovery) };
                    break;
                case ResponseFact:
                case TimeoutFact:
                    var transaction = CanonicalJson.Deserialize<HostTransaction>(fact.Payload);
                    var old = FindPending(host, transaction.Request.RequestId) ??
                        throw new InvalidDataException("The host transaction is no longer pending.");
                    host = host with { Transactions = host.Transactions.Replace(old, transaction) };
                    if (transaction.Response?.Observation is { } response)
                        host = ApplyObservation(host, response, fact);
                    break;
                case ReportFact:
                    var report = CanonicalJson.Deserialize<EquipmentNotification>(fact.Payload);
                    host = ApplyObservation(host with { ReportsSeen = host.ReportsSeen.Add(report.MessageId) }, report, fact);
                    break;
                default:
                    throw new InvalidDataException($"Unrecognized host fact '{fact.Type}'.");
            }
        }

        return state.Set(StateKey, Encode(host));
    }

    private static EapState ApplyObservation(EapState host, EquipmentNotification observation, Fact fact)
    {
        var receipt = new ReportReceipt(observation.MessageId, fact.OccurredAt, fact.CorrelationId);
        if (observation.Alarm is { } alarm)
        {
            var alarms = host.Alarms ?? [];
            var old = alarms.SingleOrDefault(item => item.Alarm.Equipment == alarm.Equipment &&
                item.Alarm.Chamber == alarm.Chamber && item.Alarm.Cause == alarm.Cause);
            if (old is null || alarm.Version > old.Alarm.Version)
                host = host with { Alarms = old is null ? alarms.Add(new(alarm, receipt)) : alarms.Replace(old, new(alarm, receipt)) };
        }
        if (observation.Job is { } job)
        {
            var prior = host.Jobs.SingleOrDefault(item => item.Equipment == job.Equipment && item.JobId == job.JobId);
            if (prior is null || job.Version > prior.Version)
            {
                host = host with { Jobs = prior is null ? host.Jobs.Add(job) : host.Jobs.Replace(prior, job) };
                if (job.Source is not null)
                {
                    var confirmed = host.ConfirmedJobs ?? [];
                    var old = confirmed.SingleOrDefault(j => j.Equipment == job.Equipment && j.JobId == job.JobId);
                    var evidence = new ObservedJob(job.Equipment, job.JobId, job.Version, receipt);
                    host = host with { ConfirmedJobs = old is null ? confirmed.Add(evidence) : confirmed.Replace(old, evidence) };
                }
            }
        }

        if (observation.Carrier is { } port)
        {
            var old = host.Carriers.SingleOrDefault(item => item.Equipment == port.Equipment && item.Port == port.Port);
            if (old is null || IsNewCarrierObservation(old, port))
                host = host with { Carriers = old is null ? host.Carriers.Add(port) : host.Carriers.Replace(old, port) };
        }

        if (observation.Wafer is { } wafer)
        {
            var old = host.Wafers.SingleOrDefault(item => item.Equipment == wafer.Equipment && item.Wafer == wafer.Wafer);
            if (old is null || wafer.Version >= old.Version)
                host = host with { Wafers = old is null ? host.Wafers.Add(wafer) : host.Wafers.Replace(old, wafer) };
        }

        var history = host.SubstrateHistory;
        foreach (var item in observation.History)
        {
            if (!history.Any(prior => prior.Equipment == item.Equipment && prior.Wafer == item.Wafer && prior.Version == item.Version))
                history = history.Add(item);
        }
        return host with { SubstrateHistory = [.. history.OrderBy(item => item.ObservedAt).ThenBy(item => item.Version)
            .ThenBy(item => item.Equipment.Value, StringComparer.Ordinal).ThenBy(item => item.Wafer.Value, StringComparer.Ordinal)] };
    }

    private static bool IsNewCarrierObservation(CarrierObservation prior, CarrierObservation incoming) =>
        (prior.SourceStateVersion, incoming.SourceStateVersion) switch
        {
            ({ } previous, { } next) => next > previous,
            (not null, null) => false,
            // Legacy journals preserve their original equal-timestamp arrival order.
            _ => incoming.ObservedAt >= prior.ObservedAt
        };

    private static HostTransaction? FindPending(EapState state, string id) =>
        state.Transactions.SingleOrDefault(item => item.Request.RequestId == id && item.State == HostRequestState.Pending);

    internal static void Queue<T>(ITransitionDraft draft, string id, string step, string type, SimDuration delay,
        T payload, EventPhase phase = EventPhase.Completion) => draft.ScheduleAfter(
            new CommandEnvelope(CommandId(id, step), type, 1, StateKey, "eap", default, phase, Encode(payload)), delay);

    private static string CommandId(string id, string step) => FormattableString.Invariant($"eap/{id.Length}/{id}/{step}");
    private static void Publish<T>(ITransitionDraft draft, string type, T value) =>
        draft.Publish(new FactDraft(type, 1, StateKey, "eap", Encode(value)));
    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));
}

public sealed class EapReportLink : IEquipmentReportPublisher
{
    public void StageReport(IReadView view, ITransitionDraft draft, EquipmentNotification notification)
    {
        if (EapModule.Read(view) is not { Link: var link } host)
            return;
        if (EapModule.DropTerminalReport(host, notification, draft))
            return;

        var delay = link.Delay;
        if (notification.Job is { Status: ControlJobStatus.Completed } job && link.Faults is { } faults)
        {
            if (faults.DropCompletionFor == job.JobId)
                return;
            delay = faults.CompletionDelay ?? delay;
            if (faults.RetransmitCompletionAfter is { } later)
            {
                var replay = notification with { MessageId = notification.MessageId + "/redelivery" };
                EapModule.Queue(draft, replay.MessageId, "report", EapModule.Report, later, replay);
            }
        }
        EapModule.Queue(draft, notification.MessageId, "report", EapModule.Report, delay, notification);
        if (link.DuplicateMessages)
            EapModule.Queue(draft, notification.MessageId, "report-duplicate", EapModule.Report, delay, notification);
    }
}
