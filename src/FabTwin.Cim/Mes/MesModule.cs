using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Cim.Mes;

public sealed partial class MesModule(IMaterialTransitions material, IDispatchResources? resources = null) : ICommandHandler, IStateReducer, IDispatchPlanner
{
    public const string StateKey = "cim/mes";
    public const string ConfiguredFact = "MesConfigured";
    public const string AdmittedFact = "LotAdmitted";
    public const string ReleasedFact = "LotReleased";
    public const string HeldFact = "LotHeld";
    public const string HoldReleasedFact = "LotHoldReleased";
    public const string CancelledFact = "LotCancelled";
    public const string ProductionHeldFact = "LotProductionHeld";

    public IReadOnlyDictionary<string, ICommandHandler> Handlers =>
        new[] { MesCommands.Authorize, MesCommands.Verify, MesCommands.Configure, MesCommands.Admit, MesCommands.AdmitManual,
            ScheduleTick, MesCommands.Release, MesCommands.Hold,
            MesCommands.ReleaseHold, MesCommands.Cancel, MesCommands.OpenVisit, MesCommands.Dispatch, MesCommands.Advance }
            .ToImmutableDictionary(type => type, _ => (ICommandHandler)this, StringComparer.Ordinal);

    public static MesState? Read(IReadView view) => view.Get(StateKey) is { } value
        ? CanonicalJson.Deserialize<MesState>(value) : null;

    public static string? Validate(ConfigureMes config)
    {
        if (config.Routes.IsDefaultOrEmpty || config.Routes.Any(route => route is null || string.IsNullOrWhiteSpace(route.Id) ||
            route.Revision <= 0 || route.Products.IsDefaultOrEmpty || route.Products.Any(string.IsNullOrWhiteSpace) ||
            route.Products.Distinct(StringComparer.Ordinal).Count() != route.Products.Length || route.Operations.IsDefaultOrEmpty ||
            route.Operations.Any(operation => operation is null || string.IsNullOrWhiteSpace(operation.Id) ||
                string.IsNullOrWhiteSpace(operation.EquipmentGroup) || string.IsNullOrWhiteSpace(operation.RecipeId)) ||
            route.Operations.Select(operation => operation.Id).Distinct(StringComparer.Ordinal).Count() != route.Operations.Length))
            return "Routing requires qualified products, versioned route IDs, and unique ordered operations with a group and recipe.";

        if (config.Routes.Select(route => (route.Id, route.Revision)).Distinct().Count() != config.Routes.Length)
            return "Route IDs and revisions must be unique.";
        if (config.Tools is { } tools && (tools.IsDefault || tools.Any(tool => tool is null ||
            string.IsNullOrWhiteSpace(tool.Group) || string.IsNullOrWhiteSpace(tool.Equipment.Value) ||
            string.IsNullOrWhiteSpace(tool.Port.Value)) || tools.Distinct().Count() != tools.Length))
            return "RTD resource bindings must be unique and name a group, tool, and port.";
        if (config.Transport is { Timeout.Microseconds: 0 })
            return "The production transport timeout must be positive.";
        return null;
    }

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        var state = Read(view);
        if (command.Type == MesCommands.Configure)
        {
            var configuration = CanonicalJson.Deserialize<ConfigureMes>(command.Payload);
            if (state is not null)
                draft.Reject("MES has already been configured.");
            else if (Validate(configuration) is { } error)
                draft.Reject(error);
            else
                Publish(draft, ConfiguredFact, StateKey, configuration);
            return;
        }

        if (state is null)
        {
            draft.Reject("MES is not configured.");
            return;
        }
        if (command.Type is MesCommands.Admit or MesCommands.AdmitManual)
        {
            Admit(state, CanonicalJson.Deserialize<LotDefinition>(command.Payload), view, draft, command.Type == MesCommands.Admit);
            return;
        }
        if (command.Type == ScheduleTick)
        {
            CheckDeadline(command, state, view, draft);
            return;
        }
        if (command.Type == MesCommands.OpenVisit)
        {
            if (command.CausationId is null)
                draft.Reject("Only the planner may open a route visit.");
            else
                OpenVisit(state, CanonicalJson.Deserialize<OpenVisitRequest>(command.Payload), view, draft);
            return;
        }
        if (command.Type == MesCommands.Dispatch)
        {
            if (command.CausationId is null)
                draft.Reject("Only the dispatch planner may submit a production decision.");
            else
                CommitDispatch(state, CanonicalJson.Deserialize<DispatchTicket>(command.Payload), view, draft);
            return;
        }
        if (command.Type == MesCommands.Advance)
        {
            if (command.CausationId is null)
                draft.Reject("Only the production planner may advance a visit.");
            else
                AdvanceVisit(state, CanonicalJson.Deserialize<VisitTicket>(command.Payload), view, draft);
            return;
        }

        if (command.Type is MesCommands.Authorize or MesCommands.Verify)
        {
            Recover(command, state, view, draft);
            return;
        }
        var action = CanonicalJson.Deserialize<LotAction>(command.Payload);
        if (state.Lots.SingleOrDefault(item => item.Definition.Id == action.LotId) is not { } lot ||
            (action.ExpectedVersion ?? command.ExpectedVersion) is { } expected && expected != lot.Version ||
            action.ExpectedVersion is { } payloadVersion && command.ExpectedVersion is { } commandVersion && payloadVersion != commandVersion)
        {
            draft.Reject("The lot or its expected version does not match.");
            return;
        }

        switch (command.Type)
        {
            case MesCommands.Release when lot.Status == LotState.Created && view.Now >= lot.Definition.ReleaseTime:
                Release(lot, view, draft);
                break;
            case MesCommands.Hold when lot.Status is LotState.Released or LotState.WaitingDispatch or LotState.InProduction &&
                !string.IsNullOrWhiteSpace(action.Reason):
                Change(draft, HeldFact, lot with { BeforeHold = lot.Status, Status = LotState.Held, Reason = action.Reason });
                break;
            case MesCommands.ReleaseHold when lot.Reason == "CQT_EXPIRED":
                draft.Reject("An expired queue window requires engineering disposition.");
                return;
            case MesCommands.ReleaseHold when lot is { Status: LotState.Held, BeforeHold: { } before }:
                var released = lot with { Status = before, BeforeHold = null, Reason = null };
                Change(draft, HoldReleasedFact, released);
                if (before == LotState.InProduction &&
                    state.Visits.SingleOrDefault(v => v.Id == lot.CurrentVisitId) is { Status: VisitState.Completed } final &&
                    final.Index == RouteFor(state, lot.Definition)!.Operations.Length - 1)
                    Change(draft, LotCompletedFact, released with
                    {
                        Version = checked(lot.Version + 1), Status = LotState.Completed, FinishedAt = view.Now
                    });
                break;
            case MesCommands.Cancel when (lot.Status is LotState.Created or LotState.Released or LotState.WaitingDispatch ||
                    lot.BeforeHold is LotState.Released or LotState.WaitingDispatch) && CanCancel(lot, view):
                Change(draft, CancelledFact, lot with
                {
                    Status = LotState.Cancelled, FinishedAt = view.Now, BeforeHold = null, Reason = action.Reason
                });
                break;
            default:
                draft.Reject("The lot lifecycle does not permit this action.");
                break;
        }
    }

    public SimulationState Apply(Fact fact, SimulationState state)
    {
        if (fact.Module != "mes")
            return state;
        var current = state.Get(StateKey);
        if (fact.Type == ConfiguredFact && current is null)
        {
            var configuration = CanonicalJson.Deserialize<ConfigureMes>(fact.Payload);
            if (Validate(configuration) is { } error)
                throw new InvalidDataException(error);
            return state.Set(StateKey, Encode(new MesState(configuration.Routes, [])
                { Scheduling = configuration.Scheduling, Tools = configuration.Tools ?? [], Transport = configuration.Transport }));
        }
        if (current is not { } value)
            throw new InvalidDataException("MES must be configured before applying lot facts.");

        var mes = CanonicalJson.Deserialize<MesState>(value);
        if (fact.Type is Opened or Changed or Closed)
            return state.Set(StateKey, Encode(ApplyRecovery(fact, mes)));
        if (fact.Type is VisitCreatedFact or VisitChangedFact or VisitCompletedFact)
            return state.Set(StateKey, Encode(ApplyVisit(fact, mes)));
        if (fact.Type is DispatchDecisionFact or DispatchWaitingFact)
            return state.Set(StateKey, Encode(ApplyDispatch(fact, mes)));

        var next = CanonicalJson.Deserialize<ProductionLot>(fact.Payload);
        var before = mes.Lots.SingleOrDefault(item => item.Definition.Id == fact.Subject);
        bool valid = fact.Type switch
        {
            AdmittedFact => before is null && next.Version == 1 && next.Status == LotState.Created,
            ReleasedFact => before is { Status: LotState.Created } && next.Status == LotState.Released &&
                next.ReleasedAt == fact.OccurredAt && fact.OccurredAt >= next.Definition.ReleaseTime,
            HeldFact => before is { Status: LotState.Held, BeforeHold: not null } && next.Reason == "CQT_EXPIRED"
                ? next.Status == LotState.Held && next.BeforeHold == before.BeforeHold && before.Reason != next.Reason
                : before?.Status is LotState.Released or LotState.WaitingDispatch or LotState.InProduction &&
                next.Status == LotState.Held && next.BeforeHold == before.Status && !string.IsNullOrWhiteSpace(next.Reason),
            HoldReleasedFact => before?.Status == LotState.Held && next.Status == before.BeforeHold && next.BeforeHold is null,
            ProductionHeldFact => before?.Status is LotState.InProduction or LotState.Held && next.Status == LotState.Held &&
                next.BeforeHold is null && !string.IsNullOrWhiteSpace(next.Reason) &&
                mes.Visits.Any(visit => visit.Id == next.CurrentVisitId && visit.Status == VisitState.Held),
            CancelledFact => before?.Status is LotState.Created or LotState.Released or LotState.WaitingDispatch or LotState.Held &&
                next.Status == LotState.Cancelled && next.FinishedAt == fact.OccurredAt,
            LotCompletedFact => before?.Status == LotState.InProduction &&
                next.Status == LotState.Completed && next.FinishedAt == fact.OccurredAt &&
                before!.CurrentVisitId is { } lastId && mes.Visits.SingleOrDefault(visit => visit.Id == lastId) is
                    { Status: VisitState.Completed } last && last.Index == RouteFor(mes, next.Definition)!.Operations.Length - 1,
            _ => false
        };
        if (!valid || next.Definition.Id != fact.Subject || before is not null &&
            (next.Version != checked(before.Version + 1) || next.Home != before.Home ||
                CanonicalJson.Hash(next.Definition) != CanonicalJson.Hash(before.Definition)))
            throw new InvalidDataException("MES fact violates the lot lifecycle or immutable production identity.");

        var lots = before is null ? mes.Lots.Add(next) : mes.Lots.Replace(before, next);
        if (next.Status == LotState.Cancelled && next.CurrentVisitId is { } visitId &&
            mes.Visits.SingleOrDefault(item => item.Id == visitId) is { Status: VisitState.Ready } ready)
        {
            mes = mes with { Visits = mes.Visits.Replace(ready, ready with
                { Status = VisitState.Cancelled, Version = checked(ready.Version + 1), FinishedAt = fact.OccurredAt }) };
        }
        return state.Set(StateKey, Encode(mes with { Lots = lots }));
    }

    private void Admit(MesState state, LotDefinition definition, IReadView view, ITransitionDraft draft, bool automaticRelease)
    {
        var route = RouteFor(state, definition);
        var ledger = material.Read(view);
        var carrier = ledger.FindCarrier(definition.Carrier);
        var members = ledger.ReadSlotMap(definition.Carrier)?.Occupied.Select(item => item.Wafer)
            .OrderBy(item => item.Value, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(definition.Id) ||
            state.Lots.Any(item => item.Definition.Id == definition.Id || item.Definition.Carrier == definition.Carrier) ||
            route is null || !route.Products.Contains(definition.Product, StringComparer.Ordinal) ||
            definition.DueTime is { } due && due < definition.ReleaseTime ||
            carrier is null || carrier.Location.Kind is not (CarrierLocationKind.StockerSlot or CarrierLocationKind.BufferSlot) ||
            ledger.CarrierReservations.Any(item => item.Carrier == definition.Carrier) ||
            definition.Wafers.IsDefaultOrEmpty || members is null ||
            !members.SequenceEqual(definition.Wafers.OrderBy(item => item.Value, StringComparer.Ordinal)))
        {
            draft.Reject("Lot admission requires a new lot/carrier, qualified route and exact Material FOUP membership.");
            return;
        }

        var normalized = definition with { Wafers = [.. definition.Wafers.OrderBy(item => item.Value, StringComparer.Ordinal)] };
        var expected = definition.ExpectedSlots ?? ledger.ReadSlotMap(definition.Carrier)!.Occupied;
        if (expected.IsDefaultOrEmpty || expected.Any(entry => entry.Slot < 1 || entry.Slot > carrier.Capacity) ||
            expected.DistinctBy(entry => entry.Slot).Count() != expected.Length ||
            !SameMembers(definition.Wafers, [.. expected.Select(entry => entry.Wafer)]))
        {
            draft.Reject("Invalid carrier manifest slot or wafer membership.");
            return;
        }
        var manifest = new CarrierManifest(definition.Id, definition.Carrier, [.. expected.OrderBy(entry => entry.Slot)],
            1, view.Now, definition.ExpectedSlots is null ? "AdmissionSnapshot" : "Scenario",
            $"manifest/{definition.Id}/1", true);
        Publish(draft, AdmittedFact, definition.Id, new ProductionLot(normalized, carrier.Location, LotState.Created, 1)
            { Manifest = manifest });
        if (!automaticRelease)
            return;
        SimTime release = definition.ReleaseTime < view.Now ? view.Now : definition.ReleaseTime;
        string id = FormattableString.Invariant($"mes-release/{definition.Id.Length}/{definition.Id}");
        draft.ScheduleAt(new(id, MesCommands.Release, 1, definition.Id, "mes", release, EventPhase.Availability,
            Encode(new LotAction(definition.Id, 1)), CorrelationId: definition.Id), release);
    }

    private static void Release(ProductionLot lot, IReadView view, ITransitionDraft draft) =>
        Change(draft, ReleasedFact, lot with { Status = LotState.Released, ReleasedAt = view.Now });

    private bool CanCancel(ProductionLot lot, IReadView view)
    {
        var ledger = material.Read(view);
        return ledger.FindCarrier(lot.Definition.Carrier)?.Location == lot.Home &&
            ledger.CarrierReservations.All(item => item.Carrier != lot.Definition.Carrier);
    }

    private static RouteDefinition? RouteFor(MesState state, LotDefinition lot) =>
        state.Routes.SingleOrDefault(route => route.Id == lot.RouteId && route.Revision == lot.RouteRevision);

    private static void Change(ITransitionDraft draft, string type, ProductionLot lot) =>
        Publish(draft, type, lot.Definition.Id, lot with { Version = checked(lot.Version + 1) });

    private static void Publish<T>(ITransitionDraft draft, string type, string subject, T payload) =>
        draft.Publish(new FactDraft(type, 1, subject, "mes", Encode(payload)));

    private static JsonElement Encode<T>(T value) => CanonicalJson.Deserialize<JsonElement>(CanonicalJson.Serialize(value));
}
