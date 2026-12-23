using System.Collections.Immutable;
using System.Text.Json.Serialization;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Eap;

public sealed record EapLink(SimDuration Delay, SimDuration Timeout, bool DuplicateMessages, string? DropResponseFor = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LinkFaults? Faults { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompletionMonitoring? CompletionPolicy { get; init; }
    [JsonIgnore]
    public SimDuration? FirstCheck => CompletionPolicy?.Deadline ?? Faults?.CompletionDeadline;
    [JsonIgnore]
    public MonitoringBudget? CheckBudget => CompletionPolicy is { } policy ? policy.Budget : Faults?.Monitoring;
}

public sealed record CompletionMonitoring(SimDuration Deadline, MonitoringBudget? Budget = null);

public sealed record LinkFaults(string? DropCompletionFor = null, SimDuration? CompletionDelay = null,
    SimDuration? CompletionDeadline = null, bool DropQueryResponses = false,
    string? DelayResponseFor = null, SimDuration? ResponseDelay = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MonitoringBudget? Monitoring { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimDuration? RetransmitCompletionAfter { get; init; }
}

public sealed record MonitoringBudget(SimDuration Interval, int MaximumAttempts, SimDuration Total);
public enum ReconciliationPurpose { ConfirmProcessJobCreation, ConfirmControlJobCreation, ConfirmJobStart, ConfirmJobCompletion }

public enum RecoveryDecision { QuerySent, Reconciled, ManualDisposition, Monitoring, Superseded }
public sealed record Reconciliation(string OriginalId, string QueryId, EquipmentId Equipment, string JobId,
    RecoveryDecision Decision, SimTime At, string Reason, long? EvidenceVersion = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReconciliationPurpose? Purpose { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompletionAttempt? Monitor { get; init; }
}
public sealed record CompletionAttempt(int Number, int Maximum, SimTime Until, SimTime? Next = null,
    ControlJobStatus? LastState = null);

public sealed record ReportReceipt(string MessageId, SimTime ReceivedAt, string? CorrelationId);
public sealed record ObservedJob(EquipmentId Equipment, string JobId, long Version, ReportReceipt Receipt);
public sealed record ObservedAlarm(AlarmObservation Alarm, ReportReceipt Receipt);
public enum HostRequestState { Pending, Accepted, Rejected, TimedOut }
public sealed record HostTransaction(EquipmentRequest Request, HostRequestState State, EquipmentResponse? Response);
public sealed record EapState(EapLink Link, ImmutableArray<HostTransaction> Transactions, ImmutableArray<string> ReportsSeen,
    ImmutableArray<CarrierObservation> Carriers, ImmutableArray<WaferObservation> Wafers,
    ImmutableArray<WaferObservation> SubstrateHistory)
{
    public ImmutableArray<JobObservation> Jobs { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LiveLinkFault? PendingFault { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<ObservedJob>? ConfirmedJobs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<ObservedAlarm>? Alarms { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<Reconciliation>? Recoveries { get; init; }
}
