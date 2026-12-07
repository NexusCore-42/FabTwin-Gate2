using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public enum BehaviorKind
{
    InlineProcessing, ClusterTool, PeriodicClean, BatchFurnace, ConsumableSensitive, WetClean, SetupSensitive, SamplingMetrology
}

public sealed record BatchPolicy(int CarrierCapacity, SimDuration Wait, bool AllowPartial);
public sealed record MetrologyPolicy(string Module, string Type, decimal BaseValue, decimal SlotIncrement, string Unit, SimDuration Duration);
public sealed record EquipmentBehavior(ImmutableArray<BehaviorKind> Kinds, int CleanEvery = 0, int ConsumableLife = 0,
    SimDuration ServiceDuration = default, int SharedProcessCapacity = 0, BatchPolicy? Batch = null,
    MetrologyPolicy? Metrology = null);

public sealed record JoinBatch(EquipmentId Equipment, string BatchId, ChamberId Chamber, string RecipeId, CarrierId Carrier);
public sealed record SampleSlots(EquipmentId Equipment, string RunId, CarrierId Carrier, ImmutableArray<int> Slots);
public sealed record ServiceChamber(EquipmentId Equipment, ChamberId Chamber);
public sealed record Measurement(string MeasurementId, WaferId WaferId, CarrierId CarrierId, EquipmentId EquipmentId,
    string MeasurementType, decimal MeasurementValue, string Unit, SimTime SimulationTime, bool Validity);

public enum SpecialRunStatus { Waiting, Running, Completed, Expired, RecoveryRequired, Aborted }
public sealed record StagedWafer(WaferId Wafer, WaferLocation Origin, WaferLocation Working);
public sealed record BatchRun(string Id, ChamberId Chamber, string Recipe, ImmutableArray<CarrierId> Carriers,
    ImmutableArray<StagedWafer> Wafers, SpecialRunStatus Status, SimTime Deadline);
public sealed record SamplingRun(string Id, CarrierId Carrier, ImmutableArray<StagedWafer> Wafers,
    SpecialRunStatus Status, SimTime Due);
public sealed record BehaviorState(ImmutableArray<BatchRun> Batches, ImmutableArray<SamplingRun> Samples,
    ImmutableArray<Measurement> Measurements, ImmutableArray<ChamberUsage> Usage)
{
    public static BehaviorState Empty { get; } = new([], [], [], []);
    public static string Key(EquipmentId equipment) => $"device-behavior/{equipment.Value}";
    internal ChamberUsage For(ChamberId chamber) =>
        Usage.SingleOrDefault(item => item.Chamber == chamber) ?? new(chamber, 0, 0, 0);
    internal BehaviorState With(ChamberUsage usage) => this with { Usage = [.. Usage.Where(item => item.Chamber != usage.Chamber), usage] };
}
public sealed record ChamberUsage(ChamberId Chamber, int SinceClean, int Consumed, int CompletedWafers);

public static class BehaviorCommands
{
    public const string Join = "equipment.batch.join";
    public const string Sample = "equipment.metrology.sample";
    public const string Service = "equipment.service";
    public const string RecoverSample = "equipment.metrology.recover";
    internal const string Evaluate = "equipment.batch.evaluate";
    internal const string FinishSample = "equipment.metrology.finish";
}

public sealed partial class EquipmentModule
{
    internal const string BatchUpdatedFact = "FurnaceBatchChanged";
    internal const string SamplingUpdatedFact = "MetrologyRunChanged";
    internal const string MeasurementRecordedFact = "MeasurementRecorded";
    internal const string UsageChangedFact = "ChamberUsageChanged";
    internal const string ServiceStartedFact = "ChamberServiceStarted";
    internal const string ServiceCompletedFact = "ChamberServiceCompleted";
    private sealed record BatchTick(EquipmentId Equipment, string Batch, bool Deadline);
    private sealed record SampleTick(EquipmentId Equipment, string Run);

    internal static string? ValidateBehavior(EquipmentDefinition tool)
    {
        var policy = tool.Behavior;
        if (policy is null)
            return null;
        if (policy.Kinds.IsDefaultOrEmpty || policy.Kinds.Distinct().Count() != policy.Kinds.Length ||
            !policy.Kinds.All(Enum.IsDefined))
            return "A behavior profile requires unique named behaviors.";
        if (policy.CleanEvery < 0 || policy.ConsumableLife < 0 || policy.SharedProcessCapacity < 0 ||
            policy.Kinds.Contains(BehaviorKind.PeriodicClean) != (policy.CleanEvery > 0) ||
            policy.Kinds.Contains(BehaviorKind.ConsumableSensitive) != (policy.ConsumableLife > 0) ||
            ((policy.CleanEvery > 0 || policy.ConsumableLife > 0) && policy.ServiceDuration.Microseconds == 0) ||
            policy.Kinds.Contains(BehaviorKind.WetClean) && policy.SharedProcessCapacity == 0 ||
            policy.Kinds.Contains(BehaviorKind.ClusterTool) && (tool.Chambers.Length < 2 || tool.Robots.IsEmpty))
            return "Service, shared resources and cluster requirements must match the enabled behaviors.";
        if (policy.Kinds.Contains(BehaviorKind.BatchFurnace) != (policy.Batch is not null) ||
            policy.Batch is { } batch && (batch.CarrierCapacity < 2 || batch.CarrierCapacity > tool.LoadPorts.Length ||
                batch.Wait.Microseconds == 0))
            return "Batch policy requires at least two load ports and a positive formation window.";
        if (policy.Kinds.Contains(BehaviorKind.SamplingMetrology) != (policy.Metrology is not null) ||
            policy.Metrology is { } metro && (metro.Duration.Microseconds == 0 || string.IsNullOrWhiteSpace(metro.Type) ||
                string.IsNullOrWhiteSpace(metro.Unit) || !tool.Modules.Any(module =>
                    module.Kind == WaferLocationKind.MetrologyStage && module.Id == metro.Module)))
            return "Metrology policy requires a configured stage, duration, measurement type and unit.";
        return null;
    }

    internal static BehaviorState ReadBehavior(IReadView view, EquipmentId id) =>
        view.Get(BehaviorState.Key(id)) is { } value ? CanonicalJson.Deserialize<BehaviorState>(value) : BehaviorState.Empty;

    private static bool NeedsService(EquipmentState tool, ChamberState chamber, IReadView view)
    {
        if (tool.Definition.Behavior is not { } policy)
            return false;
        var counts = ReadBehavior(view, tool.Definition.Id).For(chamber.Definition.Id);
        return (policy.CleanEvery > 0 && counts.SinceClean >= policy.CleanEvery) ||
            (policy.ConsumableLife > 0 && counts.Consumed >= policy.ConsumableLife);
    }

    private static bool HasProcessCapacity(EquipmentState tool, ChamberState chamber, IReadView view) =>
        !NeedsService(tool, chamber, view) && (tool.Definition.Behavior?.SharedProcessCapacity is not > 0 ||
            tool.Chambers.Count(item => item.Work?.Kind == ChamberWorkKind.Process) < tool.Definition.Behavior.SharedProcessCapacity);

    private static bool HasConsumables(EquipmentState tool, ChamberState chamber, IReadView view, int wafers) =>
        tool.Definition.Behavior?.ConsumableLife is not > 0 ||
        wafers <= tool.Definition.Behavior.ConsumableLife - ReadBehavior(view, tool.Definition.Id).For(chamber.Definition.Id).Consumed;

    private void BeginService(CommandEnvelope command, ServiceChamber request, IReadView view, ITransitionDraft draft)
    {
        if (!JobAllowsWork(command, request.Equipment, view, draft) ||
            !TryFindChamber(view, draft, request.Equipment, request.Chamber, out var tool, out var chamber) ||
            !CanStart(tool, chamber, draft))
            return;
        if (!NeedsService(tool, chamber, view) || _material.Read(view).Wafers.Any(wafer =>
                IsChamberLocation(wafer.Location, request.Equipment, request.Chamber)) ||
            tool.Robots.Any(robot => IsChamberLocation(robot.Transfer?.Destination, request.Equipment, request.Chamber)))
        {
            draft.Reject("Chamber service requires a due, empty chamber.");
            return;
        }
        var duration = tool.Definition.Behavior!.ServiceDuration;
        var work = new ChamberWork(command.CommandId, 1, ChamberWorkKind.Service, "", [], view.Now + duration, duration, false);
        PublishChamber(draft, ServiceStartedFact, request.Equipment, chamber with { Work = work });
        ScheduleFinish(draft, request.Equipment, request.Chamber, work);
    }

    private static void FinishService(IReadView view, ITransitionDraft draft, EquipmentId equipment, ChamberState chamber)
    {
        var behavior = ReadBehavior(view, equipment);
        var usage = behavior.For(chamber.Definition.Id);
        Publish(draft, UsageChangedFact, equipment, usage with { SinceClean = 0, Consumed = 0 });
        PublishChamber(draft, ServiceCompletedFact, equipment, chamber with { Work = null });
    }

    private static void RecordProcess(IReadView view, ITransitionDraft draft, EquipmentState equipment, ChamberState chamber, int wafers)
    {
        var usage = ReadBehavior(view, equipment.Definition.Id).For(chamber.Definition.Id);
        Publish(draft, UsageChangedFact, equipment.Definition.Id, usage with
        {
            SinceClean = checked(usage.SinceClean + 1),
            Consumed = checked(usage.Consumed + wafers),
            CompletedWafers = checked(usage.CompletedWafers + wafers)
        });
    }

    private void QueueBatch(JoinBatch request, IReadView view, ITransitionDraft draft)
    {
        if (!TryFindChamber(view, draft, request.Equipment, request.Chamber, out var tool, out var chamber))
            return;
        var behavior = ReadBehavior(view, request.Equipment);
        var batch = behavior.Batches.SingleOrDefault(item => item.Id == request.BatchId);
        var material = _material.Read(view);
        var wafers = GetCarrierWafers(tool, material, request.Carrier);
        if (tool.Definition.Behavior?.Batch is not { } policy || string.IsNullOrWhiteSpace(request.BatchId) ||
            !tool.CanAcceptWork || tool.Control != EquipmentControl.Remote || FindRecipe(chamber, request.RecipeId) is null ||
            chamber.Setup != ChamberSetup.Ready || chamber.CurrentRecipe != request.RecipeId ||
            ReadJobs(view, request.Equipment).Active is not null || HoldsCarrier(view, request.Equipment, request.Carrier) ||
            HasActiveSample(behavior) || wafers.Length == 0 ||
            behavior.Batches.Any(item => item.Id != request.BatchId && IsLive(item.Status)) ||
            batch is not null && (batch.Status != SpecialRunStatus.Waiting || batch.Carriers.Length >= policy.CarrierCapacity || batch.Chamber != request.Chamber ||
                batch.Recipe != request.RecipeId || view.Now >= batch.Deadline || batch.Carriers.Contains(request.Carrier)) ||
            (batch?.Wafers.Length ?? 0) + wafers.Length > chamber.Definition.Capacity)
        {
            draft.Reject("The carrier, formation window, recipe or furnace capacity cannot accept this batch member.");
            return;
        }

        var updated = batch ?? new BatchRun(request.BatchId, request.Chamber, request.RecipeId, [], [], SpecialRunStatus.Waiting, view.Now + policy.Wait);
        var loaded = wafers.Select((wafer, index) => new StagedWafer(wafer.Id, wafer.Location,
            new WaferLocation(WaferLocationKind.ChamberSlot, request.Equipment.Value, request.Chamber.Value, updated.Wafers.Length + index + 1)));
        updated = updated with { Carriers = updated.Carriers.Add(request.Carrier), Wafers = updated.Wafers.AddRange(loaded) };
        Publish(draft, BatchUpdatedFact, request.Equipment, updated);
        if (batch is null)
            Schedule(draft, BehaviorCommands.Evaluate, request.Equipment, new BatchTick(request.Equipment, request.BatchId, true), updated.Deadline);
        if (updated.Carriers.Length == policy.CarrierCapacity)
            Schedule(draft, BehaviorCommands.Evaluate, request.Equipment, new BatchTick(request.Equipment, request.BatchId, false), view.Now);
    }

    private void EvaluateBatch(CommandEnvelope command, BatchTick tick, IReadView view, ITransitionDraft draft)
    {
        if (command.CausationId is null ||
            ReadBehavior(view, tick.Equipment).Batches.SingleOrDefault(item => item.Id == tick.Batch) is not { Status: SpecialRunStatus.Waiting } batch ||
            Read(view, tick.Equipment) is not { } tool || tool.Definition.Behavior?.Batch is not { } policy)
            return;
        if (tick.Deadline && !policy.AllowPartial && batch.Carriers.Length < policy.CarrierCapacity)
        {
            Expire();
            return;
        }
        var chamber = tool.Chambers.Single(item => item.Definition.Id == batch.Chamber);
        var capability = FindRecipe(chamber, batch.Recipe);
        var material = _material.Read(view);
        if (!tool.CanAcceptWork || tool.Control != EquipmentControl.Remote || !chamber.IsUsable || chamber.Work is not null ||
            chamber.Setup != ChamberSetup.Ready || chamber.CurrentRecipe != batch.Recipe || capability is null ||
            !HasProcessCapacity(tool, chamber, view) || !HasConsumables(tool, chamber, view, batch.Wafers.Length) ||
            tool.Robots.Any(robot => robot.Transfer is not null) ||
            batch.Carriers.Any(carrier => GetCarrierWafers(tool, material, carrier).Length == 0) ||
            _material.MoveWafers(view, draft, MakeMoves(batch.Wafers, material, returning: false)) is not null)
        {
            Expire();
            return;
        }
        var duration = FirstProcessingDuration(capability);
        var work = new ChamberWork(command.CommandId, 1, ChamberWorkKind.Process, batch.Recipe, [.. batch.Wafers.Select(item => item.Wafer)],
            view.Now + duration, duration, false);
        Publish(draft, BatchUpdatedFact, tick.Equipment, batch with { Status = SpecialRunStatus.Running });
        PublishChamber(draft, EquipmentFacts.ProcessingStarted, tick.Equipment,
            chamber with { Work = work, Processing = ChamberProcessing.Processing });
        ReportMoves(batch.Wafers, material, tick.Equipment, view, draft, returning: false);
        ScheduleFinish(draft, tick.Equipment, chamber.Definition.Id, work);

        void Expire() => Publish(draft, BatchUpdatedFact, tick.Equipment, batch with { Status = SpecialRunStatus.Expired });
    }

    private bool FinishBatch(IReadView view, ITransitionDraft draft, EquipmentId equipment, ChamberId chamber)
    {
        var batch = ReadBehavior(view, equipment).Batches.SingleOrDefault(item =>
            item.Chamber == chamber && item.Status == SpecialRunStatus.Running);
        if (batch is null)
            return true;
        var material = _material.Read(view);
        var moves = MakeMoves(batch.Wafers, material, returning: true);
        if (_material.MoveWafers(view, draft, moves) is { } reason)
        {
            draft.Reject(reason);
            return false;
        }
        Publish(draft, BatchUpdatedFact, equipment, batch with { Status = SpecialRunStatus.Completed });
        foreach (var move in moves)
            RecordWaferObservation(view, draft, equipment, move);
        return true;
    }

    private void BeginSample(SampleSlots request, IReadView view, ITransitionDraft draft)
    {
        var tool = Read(view, request.Equipment);
        var state = ReadBehavior(view, request.Equipment);
        var material = _material.Read(view);
        if (tool?.Definition.Behavior?.Metrology is not { } policy || !tool.CanAcceptWork ||
            tool.Control != EquipmentControl.Remote || string.IsNullOrWhiteSpace(request.RunId) ||
            state.Samples.Any(item => item.Id == request.RunId) || IsSpecialBusy(state) ||
            ReadJobs(view, request.Equipment).Active is not null || tool.Chambers.Any(item => item.Work is not null) ||
            tool.Robots.Any(item => item.Transfer is not null) || request.Slots.IsDefaultOrEmpty ||
            request.Slots.Distinct().Count() != request.Slots.Length)
        {
            draft.Reject("The sample requires an idle enabled device and unique requested slots.");
            return;
        }
        var module = tool.Definition.Modules.Single(item => item.Id == policy.Module);
        var candidates = GetCarrierWafers(tool, material, request.Carrier).Where(item => request.Slots.Contains(item.Location.Slot)).ToArray();
        if (candidates.Length != request.Slots.Length || candidates.Length > module.Capacity)
        {
            draft.Reject("Every requested slot must contain a wafer and fit the metrology stage.");
            return;
        }
        var wafers = candidates.Select((wafer, index) => new StagedWafer(wafer.Id, wafer.Location,
            new WaferLocation(WaferLocationKind.MetrologyStage, request.Equipment.Value, module.Id, index + 1))).ToImmutableArray();
        if (_material.MoveWafers(view, draft, MakeMoves(wafers, material, returning: false)) is { } reason)
        {
            draft.Reject(reason);
            return;
        }
        var run = new SamplingRun(request.RunId, request.Carrier, wafers, SpecialRunStatus.Running, view.Now + policy.Duration);
        Publish(draft, SamplingUpdatedFact, request.Equipment, run);
        ReportMoves(wafers, material, request.Equipment, view, draft, returning: false);
        Schedule(draft, BehaviorCommands.FinishSample, request.Equipment, new SampleTick(request.Equipment, run.Id), run.Due);
    }

    private void EndSample(CommandEnvelope command, SampleTick tick, IReadView view, ITransitionDraft draft, bool recovering)
    {
        var tool = Read(view, tick.Equipment);
        var run = ReadBehavior(view, tick.Equipment).Samples.SingleOrDefault(item => item.Id == tick.Run);
        if (!recovering && run?.Status == SpecialRunStatus.RecoveryRequired)
            return;
        if (tool?.Definition.Behavior?.Metrology is not { } policy || run is null ||
            (recovering ? run.Status != SpecialRunStatus.RecoveryRequired :
                command.CausationId is null || run.Status != SpecialRunStatus.Running || view.Now != run.Due))
        {
            draft.Reject("No matching metrology operation is eligible.");
            return;
        }

        if (!tool.CanAcceptWork)
        {
            if (recovering)
                draft.Reject("Clear the device fault before returning the samples.");
            else
                Publish(draft, SamplingUpdatedFact, tick.Equipment, run with { Status = SpecialRunStatus.RecoveryRequired });
            return;
        }
        var material = _material.Read(view);
        if (_material.MoveWafers(view, draft, MakeMoves(run.Wafers, material, returning: true)) is { } reason)
        {
            draft.Reject(reason);
            return;
        }
        if (!recovering)
        {
            foreach (var sampled in run.Wafers)
            {
                string id = FormattableString.Invariant($"{tick.Equipment.Value.Length}/{tick.Equipment.Value}/{run.Id.Length}/{run.Id}/{sampled.Origin.Slot}");
                Publish(draft, MeasurementRecordedFact, tick.Equipment, new Measurement(id, sampled.Wafer, run.Carrier, tick.Equipment,
                    policy.Type, policy.BaseValue + sampled.Origin.Slot * policy.SlotIncrement, policy.Unit, view.Now, true));
            }
        }
        Publish(draft, SamplingUpdatedFact, tick.Equipment, run with { Status = recovering ? SpecialRunStatus.Aborted : SpecialRunStatus.Completed });
        ReportMoves(run.Wafers, material, tick.Equipment, view, draft, returning: true);
    }

    private static WaferRecord[] GetCarrierWafers(EquipmentState tool, MaterialState material, CarrierId id) =>
        material.FindCarrier(id) is { Location.Kind: CarrierLocationKind.LoadPort } physical &&
        PortIsReady(tool, new LoadPortId(physical.Location.Owner)) &&
        !material.CarrierReservations.Any(reservation => reservation.Carrier == id)
            ? material.Wafers.Where(wafer => wafer.Location.Kind == WaferLocationKind.CarrierSlot && wafer.Location.Owner == id.Value)
                .OrderBy(wafer => wafer.Location.Slot).ToArray() : [];

    private static WaferMove[] MakeMoves(ImmutableArray<StagedWafer> wafers, MaterialState material, bool returning) =>
        [.. wafers.Select(wafer => new WaferMove(wafer.Wafer, returning ? wafer.Working : wafer.Origin,
            returning ? wafer.Origin : wafer.Working, material.FindWafer(wafer.Wafer)?.Version))];

    private void ReportMoves(ImmutableArray<StagedWafer> wafers, MaterialState material, EquipmentId equipment,
        IReadView view, ITransitionDraft draft, bool returning)
    {
        foreach (var move in MakeMoves(wafers, material, returning))
            RecordWaferObservation(view, draft, equipment, move);
    }

    private static bool IsLive(SpecialRunStatus status) =>
        status is SpecialRunStatus.Waiting or SpecialRunStatus.Running or SpecialRunStatus.RecoveryRequired;
    public static bool IsSpecialBusy(BehaviorState state) => state.Batches.Any(item => IsLive(item.Status)) || HasActiveSample(state);
    private static bool HasActiveSample(BehaviorState state) => state.Samples.Any(item => IsLive(item.Status));
    private static bool SpecialHoldsCarrier(BehaviorState state, CarrierId carrier) =>
        state.Batches.Any(item => IsLive(item.Status) && item.Carriers.Contains(carrier)) ||
        state.Samples.Any(item => IsLive(item.Status) && item.Carrier == carrier);
}
