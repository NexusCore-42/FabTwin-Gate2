using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Equipment;
using FabTwin.Material;

namespace FabTwin.Cli;

internal sealed class Gate3aAudit
{
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<(string Execution, bool Pickup)> _physicalLegs = [];
    private readonly HashSet<string> _recoveryOrders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VehicleTime> _vehicleTimes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _segmentOccupancy = new(StringComparer.Ordinal);
    private readonly List<InvariantViolation> _violations = [];
    private HashSet<(string Vehicle, string Segment, string Zone)> _controlWaits = [];
    private FleetState? _fleet;
    private MaterialState _material = MaterialState.Empty;
    private MaterialState? _initialMaterial;
    private McsState _mcs = McsState.Empty;
    private SimTime _lastTime;
    private long _factCount;
    private long _factBatchCount;
    private long _orderWaitTime;
    private long _trafficWaitTime;
    private long _stockerWaitTime;
    private long _bufferWaitTime;
    private long _zoneWaitCount;
    private int _queuePeak;

    public bool Passed => _violations.Count == 0;

    public void Observe(CommitRecord record, SimulationState state)
    {
        var elapsed = record.Now.Microseconds - _lastTime.Microseconds;
        if (_fleet is not null && elapsed > 0)
            MeasureInterval(_fleet, _material, _mcs, elapsed);
        _lastTime = record.Now;

        if (record.Trigger is { } trigger)
            _pending.Remove(trigger.Command.CommandId);
        foreach (var cancelled in record.Cancelled)
            _pending.Remove(cancelled);
        foreach (var addition in record.Added)
            _pending.Add(addition.Command.CommandId);
        _queuePeak = Math.Max(_queuePeak, _pending.Count);

        if (record.Facts.IsEmpty)
            return;

        _factCount = checked(_factCount + record.Facts.Length);
        _factBatchCount++;
        var issues = new List<string>();
        foreach (var fact in record.Facts)
        {
            AuditFact(fact, issues);
            if (fact.Type != MaterialModule.AdmissionFact) continue;
            var receipt = CanonicalJson.Deserialize<ExternalAdmission>(fact.Payload);
            if (_initialMaterial is null || record.Trigger?.Command is not { Type: MaterialModule.AdmitCommand } input ||
                input.CommandId != receipt.AdmissionId || input.Source != "studio/" + receipt.Operator ||
                CanonicalJson.Hash(input.Payload) != CanonicalJson.Hash(fact.Payload) ||
                record.Facts.Length != 1 || _material.FindCarrier(receipt.Carrier.Id) != null ||
                receipt.Wafers.Any(w => _material.FindWafer(w.Id) != null))
                issues.Add("INV-C09 external admission lacks unique matching input evidence.");
            else
                _initialMaterial = _initialMaterial with
                {
                    Carriers = _initialMaterial.Carriers.Add(receipt.Carrier),
                    Wafers = _initialMaterial.Wafers.AddRange(receipt.Wafers)
                };
        }
        if (state.Get(MaterialModule.StateKey) is { } ledger)
        {
            _material = CanonicalJson.Deserialize<MaterialState>(ledger);
            _initialMaterial ??= _material;
        }
        _mcs = state.Get(McsModule.StateKey) is { } orders ? CanonicalJson.Deserialize<McsState>(orders) : McsState.Empty;
        _fleet = state.Get(FleetModule.StateKey) is { } fleet ? CanonicalJson.Deserialize<FleetState>(fleet) : null;
        if (_fleet is not null && _initialMaterial is not null)
        {
            issues.AddRange(FleetReadiness.Check(_fleet, _material, _initialMaterial));
            CheckEquipmentAndOrders(state, _fleet, _material, _mcs, issues);
            ObserveControlZoneWaits(_fleet);
        }
        if (issues.Count > 0)
            _violations.Add(new(record.CommitSequence, record.StateVersion, record.Now.Microseconds, [.. issues]));
    }

    public object InvariantReport => new
    {
        passed = Passed,
        checkedFactBatches = _factBatchCount,
        violations = _violations
    };

    public object DomainMetrics()
    {
        var completed = _mcs.Orders.Where(order => order.Status == TransportOrderStatus.Completed).ToArray();
        return new
        {
            statisticalWindowMicroseconds = _lastTime.Microseconds,
            orderCount = _mcs.Orders.Length,
            completedOrders = completed.Length,
            cancelledOrders = _mcs.Orders.Count(order => order.Status == TransportOrderStatus.Cancelled),
            failedOrders = _mcs.Orders.Count(order => order.Status == TransportOrderStatus.Failed),
            recoveredOrders = _mcs.Orders.Count(order => order.IsTerminal && _recoveryOrders.Contains(order.OrderId)),
            averageCompletedTransportMicroseconds = completed.Length == 0 ? 0
                : completed.Average(order => (decimal)(order.FinishedAt!.Value.Microseconds - order.RequestedAt.Microseconds)),
            totalTransportWaitMicroseconds = _orderWaitTime,
            totalTrafficBlockedMicroseconds = _trafficWaitTime,
            stockerFullWaitMicroseconds = _stockerWaitTime,
            bufferFullWaitMicroseconds = _bufferWaitTime,
            controlZoneWaitCount = _zoneWaitCount,
            factCount = _factCount,
            schedulerQueuePeak = _queuePeak,
            oht = _fleet?.Vehicles.Select(vehicle =>
            {
                _vehicleTimes.TryGetValue(vehicle.Id, out var time);
                return new
                {
                    vehicle.Id,
                    emptyMoveMicroseconds = time.Empty,
                    loadedMoveMicroseconds = time.Loaded,
                    movingUtilization = Ratio(checked(time.Empty + time.Loaded), _lastTime.Microseconds)
                };
            }),
            trackSegments = _fleet?.Definition.Segments.OrderBy(segment => segment.Id, StringComparer.Ordinal).Select(segment =>
            {
                _segmentOccupancy.TryGetValue(segment.Id, out var occupancy);
                return new
                {
                    segment.Id,
                    occupiedVehicleMicroseconds = occupancy,
                    utilization = Ratio(occupancy, (decimal)_lastTime.Microseconds * segment.Capacity)
                };
            })
        };
    }

    private void AuditFact(Fact fact, List<string> issues)
    {
        if (fact.Type == FleetModule.RecoveryRequiredFact && fact.Payload.GetProperty("execution").DeserializeOrderId() is { } order)
            _recoveryOrders.Add(order);
        if (fact.Type != MaterialModule.CarrierMovedFact)
            return;

        var token = fact.Payload.GetProperty("reservationId").GetString();
        var lease = _material.CarrierReservations.SingleOrDefault(item => item.ReservationId == token);
        if (lease?.Stamp is not { } stamp)
        {
            issues.Add($"Missing fleet custody lease for movement '{token}'.");
            return;
        }
        bool pickup = fact.Payload.GetProperty("to").GetProperty("kind").GetString() == nameof(CarrierLocationKind.Oht);
        if (!_physicalLegs.Add((stamp.ExecutionId, pickup)))
            issues.Add($"Duplicate {(pickup ? "pickup" : "delivery")} for '{stamp.ExecutionId}'.");
    }

    private static void CheckEquipmentAndOrders(SimulationState state, FleetState fleet,
        MaterialState material, McsState mcs, List<string> issues)
    {
        var tools = state.Values.Where(pair => pair.Key.StartsWith("equipment/", StringComparison.Ordinal))
            .Select(pair => CanonicalJson.Deserialize<EquipmentState>(pair.Value));
        foreach (var tool in tools)
        {
            foreach (var port in tool.LoadPorts.Where(item => item.ReservationId is not null))
            {
                var slot = new CarrierLocation(CarrierLocationKind.LoadPort, port.Definition.Id.Value, 1);
                var lease = material.CarrierReservations.SingleOrDefault(item => item.ReservationId == port.ReservationId);
                var occupant = material.Carriers.SingleOrDefault(carrier => carrier.Location == slot);
                bool shouldHaveCarrier = port.HandoffUnloading != port.TransferConfirmed;
                var execution = fleet.Executions.SingleOrDefault(item => item.ReservationId == port.ReservationId &&
                    item.Port == new E84PortTarget(tool.Definition.Id, port.Definition.Id));
                if (lease is null || lease.Carrier != port.HandoffCarrier ||
                    (port.HandoffUnloading ? lease.Source : lease.Destination) != slot || execution is null ||
                    execution.Unloading != port.HandoffUnloading ||
                    (shouldHaveCarrier ? occupant?.Id != port.HandoffCarrier : occupant is not null))
                    issues.Add($"E84 port '{port.Definition.Id.Value}' does not match its execution, lease or physical custody.");
            }
        }

        foreach (var order in mcs.Orders)
        {
            if (order.ExecutionId is { } id && !fleet.Executions.Any(execution => execution.Id == id &&
                execution.Demand.OrderId == order.OrderId && execution.Demand.Carrier == order.Demand.Carrier))
                issues.Add($"MCS order '{order.OrderId}' refers to a different or missing execution.");
            if (order.Status == TransportOrderStatus.Completed &&
                (order.LastProgress is not { CustodyConfirmed: true, ExecutionId: { } completedId, ReservationId: { } completedLease } ||
                 !fleet.Executions.Any(execution => execution.Id == completedId && execution.Phase == FleetPhase.Completed &&
                     execution.FinishedAt is not null && execution.ReservationId == completedLease) ||
                 material.CarrierReservations.Any(lease => lease.ReservationId == completedLease)))
                issues.Add($"MCS order '{order.OrderId}' completed without confirmed custody and released reservation.");
        }
    }

    private void MeasureInterval(FleetState fleet, MaterialState material, McsState mcs, long elapsed)
    {
        foreach (var vehicle in fleet.Vehicles)
        {
            if (vehicle.Segment is { } segment)
                _segmentOccupancy[segment] = checked(_segmentOccupancy.GetValueOrDefault(segment) + elapsed);
            if (vehicle is not { Motion: FleetMotion.Moving, Permit: { } permit })
                continue;
            var before = _vehicleTimes.GetValueOrDefault(vehicle.Id);
            _vehicleTimes[vehicle.Id] = permit.Loaded
                ? before with { Loaded = checked(before.Loaded + elapsed) }
                : before with { Empty = checked(before.Empty + elapsed) };
        }

        var pendingOrders = mcs.Orders.Count(order => order.Status is TransportOrderStatus.Requested or
            TransportOrderStatus.Accepted or TransportOrderStatus.WaitingForResources);
        _orderWaitTime = checked(_orderWaitTime + pendingOrders * elapsed);
        _trafficWaitTime = checked(_trafficWaitTime + FleetModule.TrafficWaits(fleet).Length * elapsed);
        foreach (var wait in FleetModule.StorageWaits(fleet, material))
        {
            if (wait.Reason is not ("destination-occupied" or "destination-reserved"))
                continue;
            if (wait.Slot.Kind == CarrierLocationKind.StockerSlot)
                _stockerWaitTime = checked(_stockerWaitTime + elapsed);
            else if (wait.Slot.Kind == CarrierLocationKind.BufferSlot)
                _bufferWaitTime = checked(_bufferWaitTime + elapsed);
        }
    }

    private void ObserveControlZoneWaits(FleetState fleet)
    {
        var waits = FleetModule.TrafficWaits(fleet).SelectMany(wait => wait.Blockers.Where(blocker => blocker.Kind == "zone")
            .Select(blocker => (wait.VehicleId, wait.SegmentId, blocker.ResourceId))).ToHashSet();
        _zoneWaitCount = checked(_zoneWaitCount + waits.Count(wait => !_controlWaits.Contains(wait)));
        _controlWaits = waits;
    }

    private static decimal Ratio(long numerator, decimal denominator) =>
        denominator == 0 ? 0 : decimal.Round(numerator / denominator, 9);

    private readonly record struct VehicleTime(long Empty, long Loaded);
    private sealed record InvariantViolation(long CommitSequence, long StateVersion, long AtMicroseconds, string[] Issues);
}

file static class FleetAuditJson
{
    public static string? DeserializeOrderId(this System.Text.Json.JsonElement execution) =>
        execution.ValueKind == System.Text.Json.JsonValueKind.Object
            ? execution.GetProperty("demand").GetProperty("orderId").GetString() : null;
}
