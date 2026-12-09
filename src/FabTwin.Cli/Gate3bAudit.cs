using System.Collections.Immutable;
using FabTwin.Amhs;
using FabTwin.Cim.Mcs;
using FabTwin.Cim.Mes;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;
using FabTwin.Eap;
using FabTwin.Equipment;
using FabTwin.Material;

namespace FabTwin.Cli;

internal sealed class Gate3bAudit
{
    private readonly Gate3aAudit _logistics = new();
    private readonly Dictionary<EquipmentId, EquipmentState> _equipment = [];
    private readonly Dictionary<EquipmentId, EquipmentJobs> _jobs = [];
    private readonly Dictionary<string, HostTransaction> _transactions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProcessingRun> _runs = new(StringComparer.Ordinal);
    private readonly HashSet<(string Visit, WaferId Wafer)> _processed = [];
    private readonly HashSet<string> _settled = new(StringComparer.Ordinal);
    private readonly List<InvariantViolation> _violations = [];
    private MaterialState _material = MaterialState.Empty;
    private McsState _orders = McsState.Empty;
    private FleetState? _fleet;
    private MesState? _mes;
    private SimulationState _previous = SimulationState.Empty;
    private SimTime _lastTime;
    private long _checkedBatches;

    public bool Passed => _logistics.Passed && _violations.Count == 0;

    public object InvariantReport => new
    {
        passed = Passed,
        checkedFactBatches = _checkedBatches,
        observedSettlements = _settled.Count,
        observedProcessingStarts = _runs.Count,
        observedProcessingCompletions = _runs.Values.Count(run => run.CompletedAt is not null),
        logistics = _logistics.InvariantReport,
        violations = _violations
    };

    public object RouteHistory => (_mes?.Lots ?? []).Select(lot => new
    {
        lotId = lot.Definition.Id,
        lot.Definition.Product,
        lot.Definition.RouteId,
        lot.Definition.RouteRevision,
        lot.Status,
        lot.ReleasedAt,
        lot.FinishedAt,
        visits = _mes!.Visits.Where(visit => visit.LotId == lot.Definition.Id).OrderBy(visit => visit.Index).ThenBy(visit => visit.Attempt)
    });

    public object WaferSummary => _material.Wafers.OrderBy(wafer => wafer.Id.Value, StringComparer.Ordinal).Select(wafer => new
    {
        wafer.Id,
        wafer.Location,
        wafer.Version,
        lotId = _mes?.Lots.SingleOrDefault(lot => lot.Definition.Wafers.Contains(wafer.Id))?.Definition.Id,
        processing = _runs.Values.Where(run => run.CompletedAt is not null && run.Wafers.Contains(wafer.Id))
            .OrderBy(run => run.CompletedAt).ThenBy(run => run.Id, StringComparer.Ordinal)
            .Select(run => new
            {
                run.Id, run.VisitId, run.ProcessJobId, run.ControlJobId, run.Equipment, run.Chamber, run.Recipe,
                run.StartedAt, run.StartedCommit,
                run.CompletedAt, run.CompletedCommit
            })
    });

    public void Observe(CommitRecord record, SimulationState state)
    {
        _logistics.Observe(record, state);
        var elapsed = record.Now.Microseconds - _lastTime.Microseconds;
        if (elapsed > 0)
            MeasureInterval(elapsed);
        _lastTime = record.Now;
        if (record.Facts.IsEmpty)
            return;

        _checkedBatches++;
        var issues = new List<string>();
        var previousMes = _mes;
        RefreshState(record, state);
        foreach (var fact in record.Facts)
        {
            if (fact.Module == "eap")
                ObserveHost(fact);
            if (fact.Module == "equipment")
                CheckProcessRun(fact, issues);
            if (fact.Module == "mes")
                CheckMesFact(record, fact, previousMes, issues);
            if (fact.Type == McsModule.RequestedFact && record.Trigger?.Command.Source == "mes")
                CheckTransportRequest(fact, issues);
        }
        if (record.Facts.All(fact => fact.Module == "eap") && AuthorityChanged(_previous, state))
            issues.Add("The EAP projection changed equipment or material authority.");
        if (_mes is not null && _mes != previousMes)
            CheckMesState(_mes, issues);
        if (record.Facts.Any(fact => fact.Module is "equipment" or "material"))
            CheckDeviceOccupancy(issues);
        if (issues.Count > 0)
            _violations.Add(new(record.CommitSequence, record.StateVersion, record.Now.Microseconds, [.. issues]));
        _previous = state;
    }

    private void RefreshState(CommitRecord record, SimulationState state)
    {
        var facts = record.Facts;
        if (facts.Any(fact => fact.Module == "material"))
            _material = Read<MaterialState>(state, MaterialModule.StateKey) ?? MaterialState.Empty;
        if (facts.Any(fact => fact.Module == "mcs"))
            _orders = Read<McsState>(state, McsModule.StateKey) ?? McsState.Empty;
        if (facts.Any(fact => fact.Module == "fleet"))
            _fleet = Read<FleetState>(state, FleetModule.StateKey);
        if (facts.Any(fact => fact.Module == "mes"))
            _mes = Read<MesState>(state, MesModule.StateKey);
        foreach (var subject in facts.Where(fact => fact.Module == "equipment").Select(fact => fact.Subject).Distinct(StringComparer.Ordinal))
        {
            var id = new EquipmentId(subject);
            if (Read<EquipmentState>(state, EquipmentState.Key(id)) is { } equipment)
                _equipment[id] = equipment;
            var key = EquipmentJobs.Key(id);
            if (state.Get(key) is { } encoded && !Nullable.Equals(_previous.Get(key), encoded))
                _jobs[id] = CanonicalJson.Deserialize<EquipmentJobs>(encoded);
        }
    }

    private bool AuthorityChanged(SimulationState before, SimulationState after) =>
        !Nullable.Equals(before.Get(MaterialModule.StateKey), after.Get(MaterialModule.StateKey)) ||
        _equipment.Keys.Any(id => !Nullable.Equals(before.Get(EquipmentState.Key(id)), after.Get(EquipmentState.Key(id))) ||
            !Nullable.Equals(before.Get(EquipmentJobs.Key(id)), after.Get(EquipmentJobs.Key(id))));

    private void ObserveHost(Fact fact)
    {
        if (fact.Type is not ("HostRequestSent" or "HostResponseReceived" or "HostRequestTimedOut"))
            return;
        var transaction = CanonicalJson.Deserialize<HostTransaction>(fact.Payload);
        _transactions[transaction.Request.RequestId] = transaction;
    }

    private void CheckProcessRun(Fact fact, List<string> issues)
    {
        if (fact.Type is not (EquipmentFacts.ProcessingStarted or EquipmentFacts.ProcessingCompleted))
            return;
        var change = CanonicalJson.Deserialize<ChamberChanged>(fact.Payload);
        var tool = _equipment[change.Equipment];
        var chamber = change.Chamber;
        var work = (fact.Type == EquipmentFacts.ProcessingStarted ? chamber.Work : change.CompletedWork);
        if (work is not { Kind: ChamberWorkKind.Process, IsPaused: false } ||
            !tool.CanAcceptWork || !chamber.IsUsable ||
            (fact.Type == EquipmentFacts.ProcessingStarted && tool.Control != EquipmentControl.Remote) ||
            !tool.Definition.RecipeIds.Contains(work.RecipeId, StringComparer.Ordinal) ||
            !chamber.Definition.Recipes.Any(recipe => recipe.RecipeId == work.RecipeId) ||
            work.Wafers.IsDefaultOrEmpty || work.Wafers.Distinct().Count() != work.Wafers.Length ||
            work.Wafers.Any(id => _material.FindWafer(id)?.Location is not { Kind: WaferLocationKind.ChamberSlot } location ||
                location.Owner != change.Equipment.Value || location.Position != chamber.Definition.Id.Value ||
                location.Slot <= 0 || location.Slot > chamber.Definition.Capacity))
        {
            issues.Add($"Processing fact on '{change.Equipment.Value}' has no qualified, accessible chamber wafer set.");
            return;
        }

        var jobs = _jobs.GetValueOrDefault(change.Equipment);
        var active = jobs?.Active;
        var control = active is null ? null : jobs!.ControlJobs.SingleOrDefault(job => job.Id == active.ControlId);
        var process = control is null || active!.ProcessIndex < 0 || active.ProcessIndex >= control.ProcessJobs.Length ? null
            : jobs!.ProcessJobs.SingleOrDefault(job => job.Id == control.ProcessJobs[active.ProcessIndex]);
        var visit = _mes?.Visits.SingleOrDefault(item => item.Equipment == change.Equipment && item.ControlJobId is not null &&
            item.ControlJobId == control?.Id && item.ProcessJobId == process?.Id);
        if (visit is not null && (active?.Operation != work.OperationId || process?.RecipeId != work.RecipeId ||
            work.Wafers.Any(wafer => !process!.Material.Any(item => item.Wafer == wafer))))
            issues.Add($"Run '{work.OperationId}' does not match the active visit's device job, recipe or wafer range.");

        if (fact.Type == EquipmentFacts.ProcessingStarted)
        {
            if (!_runs.TryAdd(work.OperationId, new(work.OperationId, change.Equipment, chamber.Definition.Id, work.RecipeId,
                    work.Wafers, fact.OccurredAt, fact.Id.CommitSequence, visit?.Id, control?.Id, process?.Id)))
                issues.Add($"Processing run '{work.OperationId}' started more than once.");
            return;
        }
        var before = Read<EquipmentState>(_previous, EquipmentState.Key(change.Equipment));
        var pending = before?.Chambers.SingleOrDefault(item => item.Definition.Id == chamber.Definition.Id)?.Work;
        if (pending is not { IsPaused: false } || pending.OperationId != work.OperationId || pending.Version != work.Version ||
            pending.Due != fact.OccurredAt || pending.PhaseIndex != work.PhaseIndex ||
            !_runs.TryGetValue(work.OperationId, out var started) || started.CompletedAt is not null ||
            started.Equipment != change.Equipment || started.Chamber != chamber.Definition.Id || started.Recipe != work.RecipeId ||
            !started.Wafers.SequenceEqual(work.Wafers) || started.StartedAt > fact.OccurredAt || started.VisitId != visit?.Id ||
            started.ControlJobId != control?.Id || started.ProcessJobId != process?.Id)
        {
            issues.Add($"Processing run '{work.OperationId}' completed with stale, duplicate or missing committed work.");
            return;
        }
        _runs[work.OperationId] = started with { CompletedAt = fact.OccurredAt, CompletedCommit = fact.Id.CommitSequence };
        if (visit is not null)
        {
            if (process?.ProcessingRuns?.Contains(work.OperationId) != true ||
                work.Wafers.Any(wafer => !process!.Processed.Contains(wafer) || !_processed.Add((visit.Id, wafer))))
                issues.Add($"Run '{work.OperationId}' is missing job proof or processes a visit wafer twice.");
        }
    }

    private void CheckMesFact(CommitRecord record, Fact fact, MesState? before, List<string> issues)
    {
        if (fact.Type is MesModule.DispatchDecisionFact or MesModule.DispatchWaitingFact)
            ObserveDispatch(fact, before, issues);
        if (fact.Type is not (MesModule.VisitCreatedFact or MesModule.VisitChangedFact or MesModule.VisitCompletedFact))
            return;
        var visit = CanonicalJson.Deserialize<OperationVisit>(fact.Payload);
        var lot = _mes!.Lots.Single(item => item.Definition.Id == visit.LotId);
        var previous = before?.Visits.SingleOrDefault(item => item.Id == visit.Id);
        if (visit.Status == VisitState.Claimed)
            CheckClaim(record, visit, lot, before, issues);
        if (visit.Status == VisitState.Arrived)
            CheckDelivery(visit, lot, visit.InboundOrderId, visit.InboundOrderVersion,
                new(CarrierLocationKind.LoadPort, visit.Port!.Value.Value, 1), issues);
        CheckHostProgress(visit, lot, previous, issues);
        if (visit.Status == VisitState.Completed)
            CheckSettlement(visit, lot, issues);
    }

    private void CheckClaim(CommitRecord record, OperationVisit visit, ProductionLot lot, MesState? before, List<string> issues)
    {
        var route = _mes!.Routes.Single(item => item.Id == lot.Definition.RouteId && item.Revision == lot.Definition.RouteRevision);
        var operation = route.Operations[visit.Index];
        var decision = record.Facts.SingleOrDefault(item => item.Type == MesModule.DispatchDecisionFact && item.Subject == visit.Id);
        var selected = decision is null ? null : CanonicalJson.Deserialize<DispatchDecision>(decision.Payload).Selected;
        if (before?.Lots.Single(item => item.Definition.Id == visit.LotId).Status != LotState.WaitingDispatch ||
            selected is null || selected.VisitId != visit.Id || selected.Equipment != visit.Equipment ||
            selected.Port != visit.Port || selected.Group != operation.EquipmentGroup || selected.Rejection is not null ||
            visit.Equipment is not { } equipment || visit.Port is not { } port ||
            !_equipment.TryGetValue(equipment, out var tool) || !tool.CanAcceptWork || tool.Control != EquipmentControl.Remote ||
            !tool.Definition.RecipeIds.Contains(operation.RecipeId, StringComparer.Ordinal) ||
            !tool.Chambers.Any(chamber => chamber.IsUsable && chamber.Work is null &&
                chamber.Definition.Recipes.Any(recipe => recipe.RecipeId == operation.RecipeId)) ||
            !tool.LoadPorts.Any(slot => slot.Definition.Id == port && slot.ReservationId is null &&
                slot.Readiness == PortTransferReadiness.Ready && slot.Recovery == PortRecovery.Clear &&
                slot.AccessMode == PortAccessMode.Automatic) ||
            _material.FindCarrier(lot.Definition.Carrier)?.Location != lot.Home)
            issues.Add($"Visit '{visit.Id}' claimed a device without an eligible lot, tool and atomic dispatch decision.");
    }

    private void CheckHostProgress(OperationVisit visit, ProductionLot lot, OperationVisit? prior, List<string> issues)
    {
        if (visit.Status is VisitState.Held or VisitState.Failed || prior?.HostRequestId is not { } requestId)
            return;
        var expected = prior.Status switch
        {
            VisitState.VerifyingIdentity => EquipmentServices.VerifyCarrier,
            VisitState.VerifyingSlots => EquipmentServices.VerifySlots,
            VisitState.EnablingAccess or VisitState.RevokingAccess => EquipmentServices.CarrierAccess,
            VisitState.CreatingProcessJob => EquipmentServices.CreateProcessJob,
            VisitState.CreatingControlJob => EquipmentServices.CreateControlJob,
            VisitState.StartingJob => EquipmentServices.StartControlJob,
            _ => null
        };
        if (expected is null)
            return;
        if (!_transactions.TryGetValue(requestId, out var transaction) || transaction.State != HostRequestState.Accepted ||
            transaction.Request.Service != expected || transaction.Request.Equipment != visit.Equipment ||
            transaction.Response is not { Accepted: true } response || response.RequestId != requestId)
        {
            issues.Add($"Visit '{visit.Id}' advanced past '{prior.Status}' without the matching accepted EAP transaction.");
            return;
        }
        if (prior.Status is not (VisitState.VerifyingIdentity or VisitState.VerifyingSlots or VisitState.EnablingAccess or VisitState.RevokingAccess))
            return;
        var observation = response.Observation?.Carrier;
        if (observation is null || observation.Equipment != visit.Equipment || observation.Port != visit.Port ||
            observation.Carrier != lot.Definition.Carrier || !observation.CarrierVerified ||
            (prior.Status != VisitState.VerifyingIdentity && !observation.SlotMapVerified) ||
            (prior.Status == VisitState.EnablingAccess && !observation.AccessGranted) ||
            (prior.Status == VisitState.RevokingAccess && observation.AccessGranted) ||
            (prior.Status == VisitState.VerifyingSlots && (observation.SlotMap is not { } map ||
                !SameWafers(map.Occupied.Select(item => item.Wafer), lot.Definition.Wafers))))
            issues.Add($"Visit '{visit.Id}' advanced past '{prior.Status}' without matching carrier verification.");
    }

    private void CheckTransportRequest(Fact fact, List<string> issues)
    {
        var order = CanonicalJson.Deserialize<TransportOrder>(fact.Payload);
        var visit = _mes?.Visits.SingleOrDefault(item => item.Id == order.CorrelationId);
        var lot = _mes?.Lots.SingleOrDefault(item => item.Definition.Id == visit?.LotId);
        var link = visit?.TransportHistory.SingleOrDefault(item => item.OrderId == order.OrderId);
        if (visit is null || lot is null || lot.CurrentVisitId != visit.Id || link is null || link.Attempt != visit.Attempt ||
            order.Demand.Carrier != lot.Definition.Carrier ||
            order.Demand.Source != link.Source || order.Demand.Destination != link.Destination ||
            (visit.InboundOrderId != order.OrderId && visit.OutboundOrderId != order.OrderId))
            issues.Add($"Order '{order.OrderId}' does not identify a current MES visit, carrier and transport leg.");
    }

    private void CheckDelivery(OperationVisit visit, ProductionLot lot, string? orderId, long? version,
        CarrierLocation destination, List<string> issues)
    {
        var order = _orders.Orders.SingleOrDefault(item => item.OrderId == orderId);
        var link = visit.TransportHistory.SingleOrDefault(item => item.OrderId == orderId);
        if (order is not { Status: TransportOrderStatus.Completed, LastProgress.CustodyConfirmed: true } ||
            order.CorrelationId != visit.Id || order.Version != version || order.Demand.Carrier != lot.Definition.Carrier ||
            order.Destination != destination || link is null || link.Attempt != visit.Attempt || link.OrderVersion != order.Version ||
            link.ExecutionId != order.ExecutionId || link.Destination != destination ||
            (visit.Completion is { } proof && proof.OutboundOrderId == orderId && proof.OutboundExecutionId != order.ExecutionId) ||
            _material.FindCarrier(lot.Definition.Carrier)?.Location != destination ||
            _material.CarrierReservations.Any(lease => lease.Carrier == lot.Definition.Carrier))
            issues.Add($"Visit '{visit.Id}' advanced without matching completed order and confirmed custody at '{destination.Owner}'.");
    }

    private void CheckSettlement(OperationVisit visit, ProductionLot lot, List<string> issues)
    {
        if (!_settled.Add(visit.Id) || visit.Completion is not { } proof)
        {
            issues.Add($"Visit '{visit.Id}' settled twice or without evidence.");
            return;
        }
        CheckDelivery(visit, lot, proof.OutboundOrderId, proof.OutboundOrderVersion, lot.Home, issues);
        var runs = proof.ProcessingRuns.Select(id => _runs.GetValueOrDefault(id)).ToArray();
        var wafers = runs.Where(run => run is not null).SelectMany(run => run!.Wafers).ToArray();
        var jobs = _jobs.GetValueOrDefault(proof.Equipment);
        var control = jobs?.ControlJobs.SingleOrDefault(item => item.Id == proof.ControlJobId);
        var process = jobs?.ProcessJobs.SingleOrDefault(item => item.Id == proof.ProcessJobId);
        if (runs.Any(run => run is null || run.CompletedAt is null || run.VisitId != visit.Id || run.Equipment != proof.Equipment ||
                run.Recipe != proof.RecipeId || run.ProcessJobId != proof.ProcessJobId || run.ControlJobId != proof.ControlJobId) ||
            control is not { Status: ControlJobStatus.Completed } || !control.ProcessJobs.Contains(proof.ProcessJobId) ||
            control.Carrier != lot.Definition.Carrier || jobs!.Revision != proof.ControlJobVersion ||
            process is not { Status: ProcessJobStatus.Completed } || process.ControlId != control.Id || process.RecipeId != proof.RecipeId ||
            process.Carrier != control.Carrier || process.ProcessingRuns is not { } actualRuns || !actualRuns.SequenceEqual(proof.ProcessingRuns) ||
            !SameWafers(process.Processed, lot.Definition.Wafers) ||
            !SameWafers(wafers, lot.Definition.Wafers) || !SameWafers(proof.ProcessedWafers, lot.Definition.Wafers) ||
            _material.ReadSlotMap(lot.Definition.Carrier) is not { } map || !SameWafers(map.Occupied.Select(item => item.Wafer), lot.Definition.Wafers))
            issues.Add($"Visit '{visit.Id}' settled without completed equipment jobs, unique chamber runs, and all returned wafers.");
    }

    private static void CheckMesState(MesState mes, List<string> issues)
    {
        if (mes.Visits.Select(visit => visit.Id).Distinct(StringComparer.Ordinal).Count() != mes.Visits.Length ||
            mes.Lots.Select(lot => lot.Definition.Carrier).Distinct().Count() != mes.Lots.Length ||
            mes.Lots.SelectMany(lot => lot.Definition.Wafers).Distinct().Count() != mes.Lots.Sum(lot => lot.Definition.Wafers.Length))
            issues.Add("Visits or lot materials contain duplicate identity.");
        if (mes.Visits.Where(visit => visit.Equipment is not null && visit.Status is not (VisitState.Completed or VisitState.Cancelled))
            .GroupBy(visit => visit.Equipment).Any(group => group.Count() > 1))
            issues.Add("More than one open visit holds the same piece of equipment.");
        foreach (var lot in mes.Lots)
        {
            var route = mes.Routes.Single(item => item.Id == lot.Definition.RouteId && item.Revision == lot.Definition.RouteRevision);
            var history = mes.Visits.Where(visit => visit.LotId == lot.Definition.Id).OrderBy(visit => visit.Index).ToArray();
            if (history.LastOrDefault()?.Id != lot.CurrentVisitId ||
                history.Any(visit => lot.ReleasedAt is null || visit.ReadySince < lot.ReleasedAt ||
                    visit.Index < 0 || visit.Index >= route.Operations.Length || route.Operations[visit.Index].Id != visit.OperationId ||
                    visit.Id != MesModule.VisitIdentity(lot.Definition, visit.Index, visit.Attempt)) ||
                history.Where((visit, index) => visit.Index != index ||
                    (index < history.Length - 1 && visit.Status != VisitState.Completed)).Any() ||
                lot.Status == LotState.Completed && (history.Length != route.Operations.Length || history[^1].Status != VisitState.Completed))
                issues.Add($"Lot '{lot.Definition.Id}' has an out-of-route, conflicting or falsely completed visit history.");
        }
    }

    private void CheckDeviceOccupancy(List<string> issues)
    {
        foreach (var tool in _equipment.Values)
        {
            var equipment = tool.Definition.Id.Value;
            foreach (var robot in tool.Robots.Where(robot => robot.Transfer is not null))
            {
                var transfer = robot.Transfer!;
                var seal = _material.WaferReservations.SingleOrDefault(item => item.Id == transfer.ReservationId);
                if (seal is null || seal.Wafer != transfer.Wafer || seal.Destination != transfer.Destination ||
                    _material.FindWafer(transfer.Wafer)?.Location != transfer.Effector ||
                    transfer.Effector.Owner != equipment || transfer.Effector.Position != robot.Definition.Id.Value ||
                    transfer.Effector.Slot <= 0 || transfer.Effector.Slot > robot.Definition.EndEffectors)
                    issues.Add($"Robot '{robot.Definition.Id.Value}' transfer differs from the Material reservation or effector occupancy.");
            }
            foreach (var chamber in tool.Chambers.Where(chamber => chamber.Work is { Kind: ChamberWorkKind.Process }))
            {
                var work = chamber.Work!;
                if ((!tool.CanAcceptWork || !chamber.IsUsable) && !work.IsPaused ||
                    work.Wafers.Any(wafer => _material.FindWafer(wafer)?.Location is not { Kind: WaferLocationKind.ChamberSlot } position ||
                        position.Owner != equipment || position.Position != chamber.Definition.Id.Value ||
                        position.Slot <= 0 || position.Slot > chamber.Definition.Capacity))
                    issues.Add($"Chamber '{chamber.Definition.Id.Value}' has active work without matched occupancy or serviceability.");
            }
        }
    }

    private static bool SameWafers(IEnumerable<WaferId> left, ImmutableArray<WaferId> right)
    {
        var members = left.ToArray();
        return members.Length == right.Length && members.ToHashSet().SetEquals(right);
    }

    private static T? Read<T>(SimulationState state, string key) where T : class =>
        state.Get(key) is { } encoded ? CanonicalJson.Deserialize<T>(encoded) : null;

    private sealed record ProcessingRun(string Id, EquipmentId Equipment, ChamberId Chamber, string Recipe,
        ImmutableArray<WaferId> Wafers, SimTime StartedAt, long StartedCommit, string? VisitId, string? ControlJobId, string? ProcessJobId,
        SimTime? CompletedAt = null, long? CompletedCommit = null);
    private sealed record InvariantViolation(long CommitSequence, long StateVersion, long AtMicroseconds, string[] Issues);

    private readonly Dictionary<EquipmentId, EquipmentTime> _equipmentTime = [];
    private readonly Dictionary<string, long> _vehicleWait = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _waitingReasons = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _blockedTime = new(StringComparer.Ordinal);
    private long _candidateCount;
    private long _rejectedCandidateCount;
    private long _dispatchWaitTime;

    public object DomainMetrics()
    {
        var lots = _mes?.Lots ?? [];
        var visits = _mes?.Visits ?? [];
        var completed = lots.Where(lot => lot.Status == LotState.Completed).ToArray();
        var settled = visits.Where(visit => visit.Status == VisitState.Completed).ToArray();
        var waferCount = completed.Sum(lot => lot.Definition.Wafers.Length);
        var dispatchCount = _mes?.Decisions.Length ?? 0;
        return new
        {
            statisticalWindow = new { fromMicroseconds = 0L, toMicroseconds = _lastTime.Microseconds },
            production = new
            {
                admittedLotCount = lots.Length,
                releasedLotCount = lots.Count(lot => lot.ReleasedAt is not null),
                completedLotCount = completed.Length,
                heldLotCount = lots.Count(lot => lot.Status == LotState.Held),
                failedLotCount = lots.Count(lot => lot.Status == LotState.Failed),
                cancelledLotCount = lots.Count(lot => lot.Status == LotState.Cancelled),
                wip = lots.Count(lot => lot.ReleasedAt is not null && lot.Status is not
                    (LotState.Completed or LotState.Cancelled or LotState.Failed)),
                completedWaferCount = waferCount,
                waferThroughputPerVirtualHour = Ratio(waferCount * 3_600_000_000m, _lastTime.Microseconds),
                averageLotCycleMicroseconds = Average(completed.Select(lot => Elapsed(lot.ReleasedAt, lot.FinishedAt))),
                lastLotCompletionMicroseconds = completed.Length == 0 ? (long?)null : completed.Max(lot => lot.FinishedAt!.Value.Microseconds),
                operationVisitCount = visits.Length,
                completedOperationVisitCount = settled.Length,
                averageOperationVisitCycleMicroseconds = Average(settled.Select(visit => Elapsed(visit.ReadySince, visit.FinishedAt))),
                linkedProcessingRunCount = _runs.Values.Count(run => run.VisitId is not null && run.CompletedAt is not null)
            },
            equipment = _equipment.Keys.OrderBy(id => id.Value, StringComparer.Ordinal).Select(id =>
            {
                var time = _equipmentTime.GetValueOrDefault(id);
                return new
                {
                    id,
                    time.ProcessingMicroseconds,
                    time.IdleMicroseconds,
                    time.FaultMicroseconds,
                    time.WaitingOrBlockedMicroseconds,
                    time.SetupMicroseconds,
                    time.MaintenanceMicroseconds,
                    utilization = Ratio(time.ProcessingMicroseconds, _lastTime.Microseconds)
                };
            }),
            logistics = new
            {
                trafficAndTransport = _logistics.DomainMetrics(),
                ohtWaitingMicroseconds = (_fleet?.Vehicles ?? []).OrderBy(vehicle => vehicle.Id, StringComparer.Ordinal)
                    .Select(vehicle => new { vehicle.Id, microseconds = _vehicleWait.GetValueOrDefault(vehicle.Id) })
            },
            rtd = new
            {
                dispatchCount,
                candidateCount = _candidateCount,
                rejectedCandidateCount = _rejectedCandidateCount,
                rejectionObservationsByReason = _waitingReasons,
                committedWaitMicrosecondsByReason = _blockedTime,
                totalFifoQueueMicroseconds = _dispatchWaitTime,
                averageFifoQueueMicroseconds = Ratio(_dispatchWaitTime, dispatchCount)
            }
        };
    }

    private void MeasureInterval(long elapsed)
    {
        var activeEquipment = (_mes?.Visits ?? []).Where(visit => visit.Status is not
            (VisitState.Completed or VisitState.Cancelled) && visit.Equipment is not null)
            .Select(visit => visit.Equipment!.Value).ToHashSet();
        foreach (var (id, tool) in _equipment)
        {
            var previous = _equipmentTime.GetValueOrDefault(id);
            _equipmentTime[id] = MeasureEquipment(previous, tool, activeEquipment.Contains(id), elapsed);
        }
        foreach (var vehicle in _fleet?.Vehicles ?? [])
        {
            if (vehicle.Motion is FleetMotion.WaitingForTraffic or FleetMotion.RecoveryRequired)
                _vehicleWait[vehicle.Id] = checked(_vehicleWait.GetValueOrDefault(vehicle.Id) + elapsed);
        }
        foreach (var (_, reason) in (_mes?.Waits ?? []).Where(candidate => candidate.Rejection is not null)
                     .Select(candidate => (candidate.VisitId, candidate.Rejection!)).Distinct())
            _blockedTime[reason] = checked(_blockedTime.GetValueOrDefault(reason) + elapsed);
    }

    private static EquipmentTime MeasureEquipment(EquipmentTime time, EquipmentState tool, bool claimed, long elapsed) => tool switch
    {
        { Processing: EquipmentProcessing.Processing } => time with { ProcessingMicroseconds = checked(time.ProcessingMicroseconds + elapsed) },
        { Maintenance: EquipmentMaintenance.Active } => time with { MaintenanceMicroseconds = checked(time.MaintenanceMicroseconds + elapsed) },
        { Health: EquipmentHealth.Down } or { Processing: EquipmentProcessing.Paused } =>
            time with { FaultMicroseconds = checked(time.FaultMicroseconds + elapsed) },
        { Processing: EquipmentProcessing.SettingUp } => time with { SetupMicroseconds = checked(time.SetupMicroseconds + elapsed) },
        _ when claimed => time with { WaitingOrBlockedMicroseconds = checked(time.WaitingOrBlockedMicroseconds + elapsed) },
        _ => time with { IdleMicroseconds = checked(time.IdleMicroseconds + elapsed) }
    };

    private void ObserveDispatch(Fact fact, MesState? before, List<string> issues)
    {
        var decision = fact.Type == MesModule.DispatchDecisionFact ? CanonicalJson.Deserialize<DispatchDecision>(fact.Payload) : null;
        var candidates = decision?.Candidates ?? CanonicalJson.Deserialize<ImmutableArray<DispatchCandidate>>(fact.Payload);
        _candidateCount = checked(_candidateCount + candidates.Length);
        foreach (var rejected in candidates.Where(item => item.Rejection is not null))
        {
            _rejectedCandidateCount++;
            var reason = rejected.Rejection!;
            _waitingReasons[reason] = checked(_waitingReasons.GetValueOrDefault(reason) + 1);
        }
        if (decision is null)
            return;
        var first = candidates.FirstOrDefault(item => item.Rejection is null);
        var visits = before?.Visits.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var lots = before?.Lots.ToDictionary(item => item.Definition.Id, StringComparer.Ordinal);
        var visit = decision.Selected is { } selected ? visits?.GetValueOrDefault(selected.VisitId) : null;
        var sorted = candidates.OrderBy(candidate => visits?.GetValueOrDefault(candidate.VisitId)?.ReadySince)
            .ThenBy(candidate => lots?.GetValueOrDefault(candidate.LotId)?.ReleasedAt)
            .ThenBy(candidate => candidate.LotId, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.VisitId, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Equipment?.Value, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Port?.Value, StringComparer.Ordinal);
        if (visit is null || decision.Selected != first || decision.At < visit.ReadySince ||
            !candidates.SequenceEqual(sorted))
            issues.Add($"Dispatch '{decision.Id}' did not select the first committed eligible FIFO candidate.");
        else
            _dispatchWaitTime = checked(_dispatchWaitTime + (decision.At.Microseconds - visit.ReadySince.Microseconds));
    }

    private static long Elapsed(SimTime? from, SimTime? to) => to!.Value.Microseconds - from!.Value.Microseconds;
    private static decimal Average(IEnumerable<long> values) => values.Select(value => (decimal)value).DefaultIfEmpty().Average();
    private static decimal Ratio(decimal numerator, long denominator) =>
        denominator == 0 ? 0 : decimal.Round(numerator / denominator, 9);

    private readonly record struct EquipmentTime(long ProcessingMicroseconds, long FaultMicroseconds, long SetupMicroseconds,
        long MaintenanceMicroseconds, long WaitingOrBlockedMicroseconds, long IdleMicroseconds);
}
