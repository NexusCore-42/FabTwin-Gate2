using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Eap;

public sealed record LiveLinkFault(string Mode, string Reason, string? EquipmentId = null,
    string? Service = null, long DelayUs = 40);

public sealed partial class EapModule
{
    public const string ArmFault = "eap.set-link-fault";
    public const string ArmedFact = "LinkFaultArmed";
    public const string ClearedFact = "LinkFaultCleared";
    public const string TriggeredFact = "LinkFaultTriggered";
    private sealed record TriggeredLinkFault(LiveLinkFault Rule, string MessageId);

    private static bool IsReadback(string service) => service is EquipmentServices.ReadCarrier or
        EquipmentServices.ReadProcessJob or EquipmentServices.ReadControlJob;

    private static bool Valid(LiveLinkFault rule, EapLink link)
    {
        if (string.IsNullOrWhiteSpace(rule.Reason) || rule.Reason.Length > 256 ||
            rule.EquipmentId != null && string.IsNullOrWhiteSpace(rule.EquipmentId)) return false;
        return rule.Mode switch
        {
            "dropCompletion" => link.FirstCheck != null && rule.Service == null,
            "slotMismatch" => rule.Service is null or EquipmentServices.VerifySlots,
            "carrierMismatch" or "carrierReadFailure" or "unknownObservation" =>
                rule.Service is null or EquipmentServices.VerifyCarrier,
            "queryTimeout" => rule.Service == null || IsReadback(rule.Service),
            "dropResponse" or "duplicate" or "delayResponse" =>
                (rule.Mode != "delayResponse" || rule.DelayUs is > 0 and <= 1000000) &&
                (rule.Service is null or EquipmentServices.VerifyCarrier or EquipmentServices.VerifySlots or
                    EquipmentServices.CarrierAccess or EquipmentServices.StartControlJob or EquipmentServices.CreateControlJob or
                    EquipmentServices.CreateProcessJob or EquipmentServices.AbortControlJob || IsReadback(rule.Service)),
            _ => false
        };
    }

    private static void SetFault(EapState state, LiveLinkFault rule, ITransitionDraft draft)
    {
        if (rule.Mode == "clear" && state.PendingFault is { } pending)
            Publish(draft, ClearedFact, pending);
        else if (state.PendingFault != null)
            draft.Reject("Clear the armed link fault before scheduling another.");
        else if (Valid(rule, state.Link))
            Publish(draft, ArmedFact, rule);
        else
            draft.Reject("Invalid rule or scope. Lost completion requires an explicit monitoring deadline.");
    }

    private static EapState ApplyFault(EapState host, Fact fact)
    {
        if (fact.Type == ArmedFact)
        {
            var rule = CanonicalJson.Deserialize<LiveLinkFault>(fact.Payload);
            if (host.PendingFault != null || !Valid(rule, host.Link))
                throw new InvalidDataException("Invalid link fault activation.");
            return host with { PendingFault = rule };
        }
        var consumed = fact.Type == TriggeredFact
            ? CanonicalJson.Deserialize<TriggeredLinkFault>(fact.Payload).Rule
            : CanonicalJson.Deserialize<LiveLinkFault>(fact.Payload);
        if (host.PendingFault == null || host.PendingFault != consumed)
            throw new InvalidDataException("Link fault does not match the active rule.");
        return host with { PendingFault = null };
    }

    private static LiveLinkFault? MatchFault(LiveLinkFault? rule, EquipmentRequest request, ITransitionDraft draft)
    {
        if (rule == null || rule.Mode == "dropCompletion" ||
            rule.EquipmentId != null && rule.EquipmentId != request.Equipment.Value ||
            rule.Service != null && rule.Service != request.Service ||
            rule.Mode == "queryTimeout" && !IsReadback(request.Service) ||
            rule.Mode == "slotMismatch" && request.Service != EquipmentServices.VerifySlots ||
            rule.Mode is "carrierMismatch" or "carrierReadFailure" or "unknownObservation" &&
                request.Service != EquipmentServices.VerifyCarrier)
            return null;
        Publish(draft, TriggeredFact, new TriggeredLinkFault(rule, request.RequestId));
        return rule;
    }

    internal static bool DropTerminalReport(EapState host, EquipmentNotification notification, ITransitionDraft draft)
    {
        if (host.PendingFault is not { Mode: "dropCompletion" } rule ||
            notification.Job is not { Status: ControlJobStatus.Completed } job ||
            rule.EquipmentId != null && job.Equipment.Value != rule.EquipmentId) return false;
        Publish(draft, TriggeredFact, new TriggeredLinkFault(rule, notification.MessageId));
        return true;
    }
}
