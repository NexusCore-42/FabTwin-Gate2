using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Amhs;
using FabTwin.Contracts;
using FabTwin.Eap;
using FabTwin.Equipment;

namespace FabTwin.Cli;

/// <summary>Arms one-shot engineering interventions. Scheduling is part of the matching domain commit.
/// A rejected command discards its entire draft. Replay only reduces the recorded rule facts.</summary>
internal sealed class LiveFaultRules : ICommandHandler
{
    public const string Arm = "engineering.arm";
    public const string Key = "engineering/rules";
    private const string Armed = "EngineeringFaultArmed";
    private const string Scheduled = "EngineeringFaultScheduled";
    private sealed record Rule(string Trigger, CommandEnvelope Fault);

    public static CommandEnvelope Create(CommandEnvelope intent, string trigger, SimTime due)
    {
        var fault = intent with
        {
            CommandId = "fault/" + intent.CommandId,
            Due = due,
            Phase = EventPhase.Availability
        };
        var rule = new Rule(trigger, fault);
        if (!Valid(rule))
            throw new ArgumentException("Trigger does not apply to the selected fault.");
        return intent with { Type = Arm, Target = Key, Payload = Encode(rule) };
    }

    private static bool Valid(Rule rule) => rule.Fault.Type switch
    {
        EquipmentCommands.Fault => rule.Trigger is "atTime" or "processingStart" or "robotTransfer" or "carrierArrival" or "hostRequest",
        FleetCommands.SetHealth => rule.Trigger is "atTime" or "ohtPickup",
        EapModule.ArmFault => rule.Trigger == "atTime",
        _ => false
    };

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var rule = CanonicalJson.Deserialize<Rule>(command.Payload);
        if (!Valid(rule) || rule.Fault.CommandId != "fault/" + command.CommandId ||
            rule.Fault.Due < view.Now || rule.Fault.Source != command.Source ||
            !command.Source.StartsWith("studio/", StringComparison.Ordinal))
        {
            draft.Reject("Invalid engineering fault rule.");
            return;
        }
        if (rule.Trigger == "atTime")
            Schedule(draft, rule, rule.Fault.Due);
        else
            draft.Publish(new(Armed, 1, Key, "engineering", Encode(rule)));
    }

    public static SimulationState Apply(Fact fact, SimulationState state)
    {
        var rule = CanonicalJson.Deserialize<Rule>(fact.Payload);
        var rules = Read(state.Get(Key));
        var old = rules.SingleOrDefault(r => r.Fault.CommandId == rule.Fault.CommandId);
        if (!Valid(rule) || fact.Subject != Key)
            throw new InvalidDataException("Invalid engineering rule.");
        if (fact.Type == Armed && rule.Trigger != "atTime" && old == null)
            return state.Set(Key, Encode(rules.Add(rule)));
        if (fact.Type == Scheduled && rule.Trigger == "atTime" && old == null)
            return state;
        if (fact.Type == Scheduled && old != null && CanonicalJson.Hash(old) == CanonicalJson.Hash(rule))
            return state.Set(Key, Encode(rules.Remove(old)));
        throw new InvalidDataException("Unknown or repeated engineering fault transition.");
    }

    // Decorate the command handler, never the host's restricted read view.
    internal sealed class Observe(ICommandHandler next) : ICommandHandler
    {
        public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
        {
            var rules = Read(view.Get(Key));
            if (rules.IsEmpty)
            {
                next.Plan(command, view, draft);
                return;
            }
            var capture = new Capture(draft, rules);
            next.Plan(command, view, capture);
            foreach (var match in capture.Matches)
                Schedule(draft, match, view.Now);
        }
    }

    private sealed class Capture(ITransitionDraft draft, ImmutableArray<Rule> rules) : ITransitionDraft
    {
        public List<Rule> Matches { get; } = [];

        public void Publish(FactDraft fact)
        {
            draft.Publish(fact);
            foreach (var rule in rules)
                if (!Matches.Contains(rule) && Match(rule, fact))
                    Matches.Add(rule);
        }

        public void Schedule(CommandEnvelope command) => draft.Schedule(command);
        public void ScheduleAt(CommandEnvelope command, SimTime due) => draft.ScheduleAt(command, due);
        public void ScheduleAfter(CommandEnvelope command, SimDuration delay) => draft.ScheduleAfter(command, delay);
        public void Cancel(string commandId) => draft.Cancel(commandId);
        public ulong NextRandom(string stream) => draft.NextRandom(stream);
        public void Reject(string reason) => draft.Reject(reason);
    }

    private static bool Match(Rule rule, FactDraft fact)
    {
        if (rule.Trigger == "ohtPickup")
            return fact.Type == FleetModule.PickedUpFact &&
                fact.Payload.GetProperty("vehicle").GetProperty("id").GetString() ==
                    CanonicalJson.Deserialize<SetFleetHealth>(rule.Fault.Payload).VehicleId;

        var target = rule.Fault.Target;
        if (rule.Trigger == "hostRequest")
            return fact.Type == "HostRequestSent" &&
                CanonicalJson.Deserialize<HostTransaction>(fact.Payload).Request.Equipment.Value == target;
        if (rule.Trigger == "carrierArrival")
            return fact.Type == FleetModule.DeliveredFact &&
                CanonicalJson.Deserialize<FleetExecution>(fact.Payload.GetProperty("execution")).Port?.Equipment.Value == target;
        if (rule.Trigger == "robotTransfer")
            return fact.Type == EquipmentFacts.WaferTransferStarted && fact.Subject == target;
        if (rule.Trigger != "processingStart" || fact.Type != EquipmentFacts.ProcessingStarted || fact.Subject != target)
            return false;
        var fault = CanonicalJson.Deserialize<SetFault>(rule.Fault.Payload);
        return fault.Chamber is null ||
            CanonicalJson.Deserialize<ChamberChanged>(fact.Payload).Chamber.Definition.Id == fault.Chamber;
    }

    private static void Schedule(ITransitionDraft draft, Rule rule, SimTime due)
    {
        draft.Publish(new(Scheduled, 1, Key, "engineering", Encode(rule)));
        draft.ScheduleAt(rule.Fault, due);
    }

    private static ImmutableArray<Rule> Read(JsonElement? value) =>
        value is { } raw ? CanonicalJson.Deserialize<ImmutableArray<Rule>>(raw) : [];
    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));
}
