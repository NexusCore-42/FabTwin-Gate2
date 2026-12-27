using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Contracts.Logistics;

namespace FabTwin.Cim.Mes;

public sealed partial class MesModule
{
    private enum VisitAction { BeginInbound, ConfirmInbound, Hold, StepHost, BeginOutbound, Settle }
    private sealed record VisitTicket(string VisitId, long Version, VisitAction Action, string? Reason = null);

    private CommandEnvelope? ProposeVisitProgress(MesState state, IReadView view)
    {
        if (state.Transport is null)
            return null;
        var ledger = material.Read(view);
        var orders = McsModule.Read(view);
        foreach (var visit in state.Visits.Where(item => item.Status is not
                 (VisitState.Ready or VisitState.Completed or VisitState.Held or VisitState.Failed or VisitState.Cancelled))
            .OrderBy(item => item.StartedAt).ThenBy(item => item.Id, StringComparer.Ordinal))
        {
            var lot = state.Lots.Single(item => item.Definition.Id == visit.LotId);
            if (lot is { Status: LotState.Held, Reason: "CQT_EXPIRED" }) continue;
            if ((NextTransport(visit, lot, ledger, orders) ?? NextEquipment(visit, lot, state, ledger, orders, view)) is not { } step)
                continue;
            return new(FormattableString.Invariant($"mes-step/{visit.Id}/{visit.Version}"), MesCommands.Advance, 1,
                StateKey, "mes", view.Now, EventPhase.Domain, Encode(step), CorrelationId: visit.Id);
        }
        return null;
    }

    private static VisitTicket? NextTransport(OperationVisit visit, ProductionLot lot, MaterialState ledger, McsState orders)
    {
        if (visit.Status == VisitState.Claimed)
        {
            if (lot.Status == LotState.Held)
                return null;
            return ledger.FindCarrier(lot.Definition.Carrier)?.Location == lot.Home
                ? new(visit.Id, visit.Version, VisitAction.BeginInbound)
                : new(visit.Id, visit.Version, VisitAction.Hold, "Dispatch source no longer has confirmed carrier custody.");
        }
        if (visit.Status != VisitState.AwaitingInbound)
            return null;
        var order = orders.Orders.SingleOrDefault(item => item.OrderId == visit.InboundOrderId);
        if (order is null || order.Status is TransportOrderStatus.Cancelled or TransportOrderStatus.Failed)
            return new(visit.Id, visit.Version, VisitAction.Hold, "Inbound transport was rejected, cancelled or failed.");
        if (order.Status != TransportOrderStatus.Completed)
            return null;
        return ValidDelivery(visit, lot, ledger, order, ToolSlot(visit))
            ? new(visit.Id, visit.Version, VisitAction.ConfirmInbound)
            : new(visit.Id, visit.Version, VisitAction.Hold, "Inbound completion does not match the active visit or physical port.");
    }

    private void AdvanceVisit(MesState state, VisitTicket proposed, IReadView view, ITransitionDraft draft)
    {
        if (state.Transport is not { } timing ||
            state.Visits.SingleOrDefault(item => item.Id == proposed.VisitId) is not { } visit ||
            visit.Version != proposed.Version)
            return;
        var lot = state.Lots.Single(item => item.Definition.Id == visit.LotId);
        if (lot.CurrentVisitId != visit.Id)
            return;
        var orders = McsModule.Read(view);
        var ledger = material.Read(view);
        if ((NextTransport(visit, lot, ledger, orders) ?? NextEquipment(visit, lot, state, ledger, orders, view)) != proposed)
            return;
        switch (proposed.Action)
        {
            case VisitAction.BeginInbound:
                var inbound = StartTransport(visit, lot, timing, lot.Home, ToolSlot(visit),
                    visit.Index == 0 ? TransportPurpose.InitialInbound : TransportPurpose.InterOperationInbound, "/in", view, draft);
                ChangeVisit(draft, visit with { Status = VisitState.AwaitingInbound, InboundOrderId = inbound.OrderId,
                    TransportHistory = visit.TransportHistory.Add(inbound) });
                break;
            case VisitAction.ConfirmInbound:
                var delivery = orders.Orders.Single(item => item.OrderId == visit.InboundOrderId);
                ChangeVisit(draft, visit with { Status = VisitState.Arrived, InboundOrderVersion = delivery.Version,
                    TransportHistory = RecordDelivery(visit, delivery) });
                break;
            case VisitAction.Hold:
                HoldProduction(draft, lot, visit, proposed.Reason!, view, ledger);
                break;
            default:
                AdvanceEquipment(state, lot, visit, proposed.Action, timing, ledger, orders, view, draft);
                break;
        }
    }

    private static CarrierLocation ToolSlot(OperationVisit visit) => new(CarrierLocationKind.LoadPort, visit.Port!.Value.Value, 1);

    private static bool ValidDelivery(OperationVisit visit, ProductionLot lot, MaterialState material, TransportOrder order,
        CarrierLocation destination) =>
        order.Status == TransportOrderStatus.Completed && order.CorrelationId == visit.Id &&
        order.Demand.Carrier == lot.Definition.Carrier && order.Destination == destination &&
        order.LastProgress is { Phase: TransportPhase.Completed, CustodyConfirmed: true, ExecutionId: not null,
            ReservationId: not null } progress &&
        progress.OrderId == order.OrderId && progress.ExecutionId == order.ExecutionId &&
        progress.Destination == destination && progress.ExecutionVersion > 0 &&
        visit.TransportHistory.Any(leg => leg.OrderId == order.OrderId && leg.Source == order.Demand.Source &&
            leg.Destination == destination && leg.Attempt == visit.Attempt) &&
        material.FindCarrier(lot.Definition.Carrier)?.Location == destination &&
        material.CarrierReservations.All(item => item.Carrier != lot.Definition.Carrier);

    private static VisitTransport StartTransport(OperationVisit visit, ProductionLot lot, ProductionTransportSettings timing,
        CarrierLocation from, CarrierLocation to, TransportPurpose purpose, string suffix, IReadView view, ITransitionDraft draft)
    {
        var orderId = visit.Id + suffix;
        var demand = new TransportDemand(orderId, lot.Definition.Carrier, from, to, lot.Definition.Priority,
            timing.Timeout, timing.PickupDelay, timing.DockDelay, timing.CompletionDelay);
        draft.ScheduleAfter(new CommandEnvelope($"mes-order/{orderId}", McsCommands.Request, 1, McsModule.StateKey, "mes",
            view.Now, EventPhase.Domain, Encode(demand), CorrelationId: visit.Id), default);
        return new(orderId, purpose, from, to, visit.Attempt);
    }

    private static System.Collections.Immutable.ImmutableArray<VisitTransport> RecordDelivery(OperationVisit visit, TransportOrder order)
    {
        var link = visit.TransportHistory.Single(item => item.OrderId == order.OrderId);
        return visit.TransportHistory.Replace(link, link with { ExecutionId = order.ExecutionId, OrderVersion = order.Version });
    }

    private void HoldProduction(ITransitionDraft draft, ProductionLot lot, OperationVisit visit, string reason,
        IReadView view, MaterialState ledger)
    {
        ChangeVisit(draft, visit with { Status = VisitState.Held, Reason = reason });
        Change(draft, ProductionHeldFact, lot with { Status = LotState.Held, BeforeHold = null, Reason = reason });
        if (visit.Equipment is not null)
            OpenRecovery(draft, lot, visit, reason, view, ledger);
    }
}
