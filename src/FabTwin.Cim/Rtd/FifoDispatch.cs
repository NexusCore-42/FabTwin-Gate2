using System.Collections.Immutable;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Cim.Rtd;

public sealed record ProductionTool(string Group, EquipmentId Equipment, LoadPortId Port);

public interface IResourceAuthorityView
{
    string? Validate(DispatchCandidate proposal, string recipe, CarrierLocation source);
}

public interface IDispatchView : IReadView
{
    IResourceAuthorityView Authority { get; }
}

public interface IDispatchResources
{
    string? Rejection(IReadView view, ProductionTool tool, string recipe, CarrierLocation source);
}

public sealed record DispatchCandidate(string LotId, string VisitId, string Group, EquipmentId? Equipment,
    LoadPortId? Port, string? Rejection)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RankDetails? Rank { get; init; }
}
public sealed record DispatchDecision(string Id, string PolicyVersion, string TieBreak, SimTime At,
    ImmutableArray<DispatchCandidate> Candidates, DispatchCandidate? Selected);

internal sealed record DispatchEvaluation(ImmutableArray<DispatchCandidate> Candidates, DispatchCandidate? Selected);

internal static class FifoDispatch
{
    internal const string Version = "fifo-v1";
    internal const string TieBreak = "ReadySince,ReleaseTime,LotId,VisitId,EquipmentId,LoadPortId";

    internal static DispatchEvaluation Evaluate(MesState state, MaterialState material, IReadView view, IDispatchResources resources)
    {
        var candidates = ImmutableArray.CreateBuilder<DispatchCandidate>();
        DispatchCandidate? selected = null;
        var ready = state.Lots.Where(lot => lot.CurrentVisitId is not null)
            .Select(lot => (Lot: lot, Visit: state.Visits.Single(item => item.Id == lot.CurrentVisitId)))
            .Where(entry => entry.Visit.Status == VisitState.Ready && entry.Lot.Status is LotState.WaitingDispatch or LotState.Held)
            .OrderBy(entry => entry.Visit.ReadySince).ThenBy(entry => entry.Lot.ReleasedAt)
            .ThenBy(entry => entry.Lot.Definition.Id, StringComparer.Ordinal).ThenBy(entry => entry.Visit.Id, StringComparer.Ordinal);
        var orders = McsModule.Read(view).Orders;
        foreach (var (lot, visit) in ready)
        {
            var route = state.Routes.Single(item => item.Id == lot.Definition.RouteId && item.Revision == lot.Definition.RouteRevision);
            var operation = route.Operations[visit.Index];
            var tools = state.Tools.Where(tool => tool.Group == operation.EquipmentGroup)
                .OrderBy(tool => tool.Equipment.Value, StringComparer.Ordinal).ThenBy(tool => tool.Port.Value, StringComparer.Ordinal)
                .ToArray();
            var carrier = material.FindCarrier(lot.Definition.Carrier);
            string? rejection = lot.Status == LotState.Held ? "lot-held"
                : carrier?.Location != lot.Home ? "custody-not-at-dispatch-source"
                : material.CarrierReservations.Any(lease => lease.Carrier == lot.Definition.Carrier) ||
                    orders.Any(order => !order.IsTerminal && order.Demand.Carrier == lot.Definition.Carrier) ? "active-transport"
                : null;
            if (tools.Length == 0)
            {
                candidates.Add(new(lot.Definition.Id, visit.Id, operation.EquipmentGroup, null, null, rejection ?? "no-equipment-in-group"));
                continue;
            }

            foreach (var tool in tools)
            {
                string? reason = rejection;
                if (reason is null)
                {
                    var destination = new CarrierLocation(CarrierLocationKind.LoadPort, tool.Port.Value, 1);
                    reason = state.Visits.Any(item => item.Equipment == tool.Equipment &&
                        item.Status is not (VisitState.Completed or VisitState.Cancelled)) ? "equipment-claimed"
                        : material.Carriers.Any(item => item.Location == destination) ? "loadport-occupied"
                        : material.CarrierReservations.Any(lease => lease.Destination == destination) ||
                            orders.Any(order => !order.IsTerminal && order.Destination == destination) ? "transport-destination-reserved"
                        : resources.Rejection(view, tool, operation.RecipeId, lot.Home);
                }
                var candidate = new DispatchCandidate(lot.Definition.Id, visit.Id, operation.EquipmentGroup, tool.Equipment, tool.Port, reason);
                // Repeated at commit against the ticket's state version. Only the authority can see private interlocks.
                if (reason is null && resources is IProductionHost)
                {
                    var dispatch = view as IDispatchView ?? throw new InvalidOperationException("Missing production resource authority.");
                    candidate = candidate with { Rejection = dispatch.Authority.Validate(candidate, operation.RecipeId, lot.Home) };
                }
                if (state.Scheduling is { } settings)
                {
                    var rank = settings.Estimate(state,lot,visit,tool.Equipment.Value,operation.RecipeId,view.Now.Microseconds);
                    candidate = candidate with { Rank = rank, Rejection = candidate.Rejection ?? rank.Blocked };
                }
                candidates.Add(candidate);
                if (candidate.Rejection is null && selected is null)
                    selected = candidate;
            }
        }
        if (state.Scheduling is { } policy)
        {
            var ordered = policy.Rank(candidates.Where(c => c.Rejection == null))
                .Concat(candidates.Where(c => c.Rejection != null)).ToImmutableArray();
            return new(ordered, ordered.FirstOrDefault(c => c.Rejection == null));
        }
        return new(candidates.ToImmutable(), selected);
    }
}
