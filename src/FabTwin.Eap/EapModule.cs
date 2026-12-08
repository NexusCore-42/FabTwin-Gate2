using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Eap;

public sealed class EapModule(IEquipmentCommunicationEndpoint equipment) : ICommandHandler, IStateReducer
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
        new[] { Configure, Send, Deliver, Receive, Timeout, Report }
            .ToImmutableDictionary(key => key, _ => (ICommandHandler)this, StringComparer.Ordinal);

    public static EapState? Read(IReadView view) => view.Get(StateKey) is { } value
        ? CanonicalJson.Deserialize<EapState>(value) : null;

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var state = Read(view);
        if (command.Type == Configure)
        {
            var link = CanonicalJson.Deserialize<EapLink>(command.Payload);
            if (state is not null || link.Timeout.Microseconds == 0)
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

        if (command.Type == Send)
        {
            var request = CanonicalJson.Deserialize<EquipmentRequest>(command.Payload);
            if (string.IsNullOrWhiteSpace(request.RequestId) || string.IsNullOrWhiteSpace(request.Equipment.Value) ||
                string.IsNullOrWhiteSpace(request.Service) || state.Transactions.Any(item => item.Request.RequestId == request.RequestId))
            {
                draft.Reject("Invalid or duplicate host request.");
                return;
            }
            Publish(draft, SentFact, new HostTransaction(request, HostRequestState.Pending, null));
            Queue(draft, request.RequestId, "deliver", Deliver, state.Link.Delay, request);
            Queue(draft, request.RequestId, "timeout", Timeout, state.Link.Timeout, request.RequestId, EventPhase.Availability);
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
                var reply = equipment.Exchange(delivered, view, draft);
                if (reply.RequestId != delivered.RequestId)
                    throw new InvalidOperationException("Equipment response identity does not match the request.");
                if (state.Link.DropResponseFor == delivered.RequestId)
                    return;
                Queue(draft, reply.RequestId, "response", Receive, state.Link.Delay, reply);
                if (state.Link.DuplicateMessages)
                    Queue(draft, reply.RequestId, "response-duplicate", Receive, state.Link.Delay, reply);
                break;
            case Receive:
                var response = CanonicalJson.Deserialize<EquipmentResponse>(command.Payload);
                if (FindPending(state, response.RequestId) is not { } pending)
                    return;
                draft.Cancel(CommandId(response.RequestId, "timeout"));
                var outcome = response.Accepted ? HostRequestState.Accepted : HostRequestState.Rejected;
                Publish(draft, ResponseFact, pending with { State = outcome, Response = response });
                break;
            case Timeout:
                if (FindPending(state, CanonicalJson.Deserialize<string>(command.Payload)) is { } timedOut)
                    Publish(draft, TimeoutFact, timedOut with { State = HostRequestState.TimedOut });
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
                case SentFact:
                    host = host with { Transactions = host.Transactions.Add(CanonicalJson.Deserialize<HostTransaction>(fact.Payload)) };
                    break;
                case ResponseFact:
                case TimeoutFact:
                    var transaction = CanonicalJson.Deserialize<HostTransaction>(fact.Payload);
                    var old = FindPending(host, transaction.Request.RequestId) ??
                        throw new InvalidDataException("The host transaction is no longer pending.");
                    host = host with { Transactions = host.Transactions.Replace(old, transaction) };
                    if (transaction.Response?.Observation is { } response)
                        host = ApplyObservation(host, response);
                    break;
                case ReportFact:
                    var report = CanonicalJson.Deserialize<EquipmentNotification>(fact.Payload);
                    host = ApplyObservation(host with { ReportsSeen = host.ReportsSeen.Add(report.MessageId) }, report);
                    break;
                default:
                    throw new InvalidDataException($"Unrecognized host fact '{fact.Type}'.");
            }
        }

        return state.Set(StateKey, Encode(host));
    }

    private static EapState ApplyObservation(EapState host, EquipmentNotification observation)
    {
        if (observation.Job is { } job)
        {
            var prior = host.Jobs.SingleOrDefault(item => item.Equipment == job.Equipment && item.JobId == job.JobId);
            if (prior is null || job.Version > prior.Version)
                host = host with { Jobs = prior is null ? host.Jobs.Add(job) : host.Jobs.Replace(prior, job) };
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
        if (EapModule.Read(view) is not { Link: var link })
            return;

        EapModule.Queue(draft, notification.MessageId, "report", EapModule.Report, link.Delay, notification);
        if (link.DuplicateMessages)
            EapModule.Queue(draft, notification.MessageId, "report-duplicate", EapModule.Report, link.Delay, notification);
    }
}
