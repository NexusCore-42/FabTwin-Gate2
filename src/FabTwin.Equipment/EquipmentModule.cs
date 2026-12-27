using System.Collections.Immutable;
using System.Text.Json;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public sealed partial class EquipmentModule : ICommandHandler
{
    private readonly IMaterialTransitions _material;
    private readonly IEquipmentReportPublisher? _reportPublisher;
    private readonly IJobRecipeValidator? _recipeValidator;
    public IRecipeAuthority? RecipeAuthority { get; init; }
    private readonly bool _productionMode;
    public Func<IReadView,string,bool>? StartBlocked { get; init; }

    public EquipmentModule(IMaterialTransitions material, IEquipmentReportPublisher? reportPublisher = null,
        IJobRecipeValidator? recipeValidator = null)
        : this(material, reportPublisher, recipeValidator, productionMode: false)
    {
    }

    public EquipmentModule(IMaterialTransitions material, IEquipmentReportPublisher? reportPublisher,
        IJobRecipeValidator? recipeValidator, bool productionMode)
    {
        _material = material ?? throw new ArgumentNullException(nameof(material));
        _reportPublisher = reportPublisher;
        _recipeValidator = recipeValidator;
        _productionMode = productionMode;
        string[] types = [
            EquipmentCommands.Configure, EquipmentCommands.Setup, EquipmentCommands.Start, EquipmentCommands.Finish,
            Acknowledge, EquipmentCommands.Fault, EquipmentCommands.Recover, EquipmentCommands.BeginTransfer,
            EquipmentCommands.CompleteTransfer, EquipmentCommands.SampleTransfer, OperatorCommand, EquipmentCommands.ChangeControl, EquipmentCommands.ChangeMaintenance, AdvanceJobCommand,
            BehaviorCommands.Join, BehaviorCommands.Evaluate, BehaviorCommands.Sample, BehaviorCommands.FinishSample,
            BehaviorCommands.RecoverSample, BehaviorCommands.Service
        ];
        Handlers = types.ToImmutableDictionary(type => type, _ => (ICommandHandler)this, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, ICommandHandler> Handlers { get; }

    public static EquipmentState? Read(IReadView view, EquipmentId equipment) =>
        view.Get(EquipmentState.Key(equipment)) is { } value ? CanonicalJson.Deserialize<EquipmentState>(value) : null;

    public LoadPortObservation? ReadLoadPort(IReadView view, EquipmentId id, LoadPortId portId)
    {
        var port = Read(view, id)?.LoadPorts.FirstOrDefault(item => item.Definition.Id == portId);
        if (port is null)
            return null;
        var location = new CarrierLocation(CarrierLocationKind.LoadPort, portId.Value, 1);
        var occupant = _material.Read(view).Carriers.SingleOrDefault(carrier => carrier.Location == location);
        return new LoadPortObservation(port, occupant?.Id,
            occupant is null ? CarrierPresence.Absent : CarrierPresence.Detected);
    }

    public void Plan(CommandEnvelope command, IReadView view, ITransitionDraft draft)
    {
        try
        {
            switch (command.Type)
            {
                case EquipmentCommands.Configure: Configure(ReadPayload<EquipmentDefinition>(command), view, draft); break;
                case EquipmentCommands.Setup: Setup(command, ReadPayload<SetupChamber>(command), view, draft); break;
                case EquipmentCommands.Start: Start(command, ReadPayload<StartProcessing>(command), view, draft); break;
                case EquipmentCommands.Finish: Finish(ReadPayload<FinishChamberWork>(command), view, draft); break;
                case Acknowledge: AcknowledgeFault(command, view, draft); break;
                case EquipmentCommands.Fault: ChangeFault(command, ReadPayload<SetFault>(command), view, draft, add: true); break;
                case EquipmentCommands.Recover: ChangeFault(command, ReadPayload<SetFault>(command), view, draft, add: false); break;
                case EquipmentCommands.BeginTransfer: BeginTransfer(command, ReadPayload<TransferWafer>(command), view, draft); break;
                case EquipmentCommands.CompleteTransfer: CompleteTransfer(ReadPayload<FinishWaferTransfer>(command), view, draft); break;
                case EquipmentCommands.SampleTransfer: SampleTransfer(command, view, draft); break;
                case OperatorCommand: OperatorAction(ReadPayload<OperatorRequest>(command),view,draft); break;
                case EquipmentCommands.ChangeControl: ChangeControl(ReadPayload<SetEquipmentControl>(command), view, draft); break;
                case EquipmentCommands.ChangeMaintenance: ChangeMaintenance(ReadPayload<SetEquipmentMaintenance>(command), view, draft); break;
                case AdvanceJobCommand: PlanJobStep(command, ReadPayload<AdvanceJob>(command), view, draft); break;
                case BehaviorCommands.Join: QueueBatch(ReadPayload<JoinBatch>(command), view, draft); break;
                case BehaviorCommands.Evaluate: EvaluateBatch(command, ReadPayload<BatchTick>(command), view, draft); break;
                case BehaviorCommands.Sample: BeginSample(ReadPayload<SampleSlots>(command), view, draft); break;
                case BehaviorCommands.FinishSample: EndSample(command, ReadPayload<SampleTick>(command), view, draft, recovering: false); break;
                case BehaviorCommands.RecoverSample: EndSample(command, ReadPayload<SampleTick>(command), view, draft, recovering: true); break;
                case BehaviorCommands.Service: BeginService(command, ReadPayload<ServiceChamber>(command), view, draft); break;
                default: draft.Reject("Unknown equipment command."); break;
            }
        }
        catch (JsonException)
        {
            draft.Reject("Invalid payload for the equipment command.");
        }
    }

    private static T ReadPayload<T>(CommandEnvelope command) => CanonicalJson.Deserialize<T>(command.Payload);

    public static string? Validate(EquipmentDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Id.Value) || definition.Chambers.IsDefaultOrEmpty ||
            definition.LoadPorts.IsDefault || definition.Robots.IsDefault || definition.Modules.IsDefault ||
            definition.RecipeIds.IsDefaultOrEmpty)
            return "Equipment ID, chambers, collections and recipe capabilities are required.";

        if (definition.RecipeIds.Any(string.IsNullOrWhiteSpace) ||
            definition.RecipeIds.Distinct(StringComparer.Ordinal).Count() != definition.RecipeIds.Length)
            return "Equipment recipe capabilities must be non-empty and unique.";

        var moduleIds = new HashSet<string>(StringComparer.Ordinal);
        bool Unique(string? id) => !string.IsNullOrWhiteSpace(id) && moduleIds.Add(id);

        foreach (var chamber in definition.Chambers)
        {
            if (chamber is null || !Unique(chamber.Id.Value) || chamber.Capacity <= 0 || chamber.Recipes.IsDefaultOrEmpty)
                return "Each chamber requires a unique module ID, positive capacity and recipe capabilities.";
            var recipes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var capability in chamber.Recipes)
            {
                if (capability is null || string.IsNullOrWhiteSpace(capability.RecipeId) ||
                    !recipes.Add(capability.RecipeId) ||
                    !definition.RecipeIds.Contains(capability.RecipeId, StringComparer.Ordinal) ||
                    capability.ProcessingDuration.Microseconds == 0)
                    return "Chamber capabilities require a supported recipe, positive processing duration and unique recipe ID.";
                if (capability.Phases is { } phases && !HasValidRecipePhases(phases, capability.ProcessingDuration))
                    return "Recipe phases require unique names and positive durations that add up to the processing duration.";
            }
        }

        if (definition.LoadPorts.Any(port => port is null || !Unique(port.Id.Value) || !Enum.IsDefined(port.AccessMode)))
            return "Each load port requires a unique module ID and valid access mode.";
        if (definition.Robots.Any(robot => robot is null || !Unique(robot.Id.Value) || robot.EndEffectors <= 0 ||
            robot.TransferDuration.Microseconds == 0 || robot.TrajectorySegments is < 1 or > 20))
            return "Each robot requires a unique module ID, positive end effector count and positive transfer duration.";
        if (definition.Modules.Any(module => module is null || !Unique(module.Id) || module.Capacity <= 0 ||
            module.Kind is not (WaferLocationKind.BufferSlot or WaferLocationKind.LoadLockSlot or
                WaferLocationKind.TransferModuleSlot or WaferLocationKind.MetrologyStage or WaferLocationKind.Quarantine or WaferLocationKind.AlignerSlot)))
            return "Internal storage requires a supported location kind, unique module ID and positive capacity.";
        var stages = definition.Modules.Where(m => m.StageDuration.HasValue).ToArray();
        var cluster = definition.Robots.Any(r => r.Vacuum);
        if (cluster && (definition.Robots.Length != 2 || definition.Robots.Count(r => r.Vacuum) != 1 ||
            definition.Robots.Any(r => r.EndEffectors != 1) || definition.Modules.Length != 3 ||
            stages.Count(m => m.Kind == WaferLocationKind.AlignerSlot && m.Capacity == 1) != 1 ||
            definition.Behavior is not null) ||
            !cluster && definition.Modules.Any(m => m.Kind == WaferLocationKind.AlignerSlot))
            return "Cluster requires one EFEM and one VTM arm, a timed aligner, buffer and single load lock.";
        if (stages.Length > 0 && (stages.Length != (cluster ? 3 : 2) ||
            stages.Count(m => m.Kind == WaferLocationKind.LoadLockSlot) != 1 ||
            stages.Count(m => m.Kind == WaferLocationKind.BufferSlot) != 1 ||
            stages.Any(m => m.StageDuration!.Value.Microseconds <= 0) ||
            stages.Any(m => m.Kind == WaferLocationKind.LoadLockSlot && m.Capacity != 1)))
            return "Serial wafer handling requires one timed buffer and one single-slot timed load lock with positive durations.";
        return ValidateBehavior(definition);
    }

    private static void Configure(EquipmentDefinition definition, IReadView view, ITransitionDraft draft)
    {
        string? error = Validate(definition);
        if (error is not null)
        {
            draft.Reject(error);
            return;
        }
        if (Read(view, definition.Id) is not null)
        {
            draft.Reject("Equipment ID already exists.");
            return;
        }
        Publish(draft, EquipmentFacts.Configured, definition.Id, definition);
    }

    private static void Setup(CommandEnvelope command, SetupChamber request, IReadView view, ITransitionDraft draft)
    {
        if (!JobAllowsWork(command, request.Equipment, view, draft))
            return;
        if (!TryFindChamber(view, draft, request.Equipment, request.Chamber, out var equipment, out var chamber))
            return;
        if (!CanStart(equipment, chamber, draft))
            return;
        if (equipment.Robots.Any(robot => IsChamberLocation(robot.Transfer?.Destination, request.Equipment, request.Chamber)))
        {
            draft.Reject("An inbound wafer transfer owns the chamber destination.");
            return;
        }
        var recipe = FindRecipe(chamber, request.RecipeId);
        if (recipe is null)
        {
            draft.Reject("Recipe is not qualified on this chamber.");
            return;
        }
        if (chamber.Setup == ChamberSetup.Ready && chamber.CurrentRecipe == request.RecipeId)
        {
            draft.Reject("Chamber is already configured for this recipe.");
            return;
        }

        var work = new ChamberWork(command.CommandId, 1, ChamberWorkKind.Setup, recipe.RecipeId, [],
            view.Now + recipe.SetupDuration, recipe.SetupDuration, false);
        PublishChamber(draft, EquipmentFacts.SetupStarted, equipment.Definition.Id,
            chamber with { Setup = ChamberSetup.Changing, Work = work });
        ScheduleFinish(draft, equipment.Definition.Id, chamber.Definition.Id, work);
    }

    private void Start(CommandEnvelope command, StartProcessing request, IReadView view, ITransitionDraft draft, RecipeSnapshot? bound = null)
    {
        if (!JobAllowsWork(command, request.Equipment, view, draft))
            return;
        if (!TryFindChamber(view, draft, request.Equipment, request.Chamber, out var equipment, out var chamber))
            return;
        if (!CanStart(equipment, chamber, draft))
            return;
        if (equipment.Environment is { } env && (command.Type != AdvanceJobCommand ||
            env is not { Pressure: Pressure.Vacuum, Door: OpenDoor.Neither, Permit: null }))
        {
            draft.Reject("Chamber requires an isolated vacuum and active cluster job.");
            return;
        }
        if (!HasProcessCapacity(equipment, chamber, view) ||
            !HasConsumables(equipment, chamber, view, request.Wafers.IsDefault ? 0 : request.Wafers.Length))
        {
            draft.Reject("Chamber service or a shared processing resource is required.");
            return;
        }
        var recipe = FindRecipe(chamber, request.RecipeId);
        if (recipe is null || chamber.Setup != ChamberSetup.Ready || chamber.CurrentRecipe != request.RecipeId)
        {
            draft.Reject("Recipe must be qualified and setup before processing.");
            return;
        }
        if (request.Wafers.IsDefaultOrEmpty || request.Wafers.Length > chamber.Definition.Capacity ||
            request.Wafers.Distinct().Count() != request.Wafers.Length)
        {
            draft.Reject("The wafer list must be unique and within chamber capacity.");
            return;
        }

        var material = _material.Read(view);
        if (ChamberEvidence(equipment, chamber, request.Wafers, material) != null ||
            equipment.Robots.Any(robot => IsChamberLocation(robot.Transfer?.Destination, request.Equipment, request.Chamber)))
        {
            draft.Reject("A wafer is not in the chamber or a transfer is still pending.");
            return;
        }

        if (view.Get(RecipeState.Key) != null && (bound == null || bound.Body.Id != recipe.RecipeId ||
            bound.Body.Chamber != request.Chamber.Value || bound.Body.Equipment != request.Equipment.Value ||
            bound.Digest != CanonicalJson.Hash(bound.Body) || !InWindow(recipe,bound.Body.DurationUs)))
        {
            draft.Reject("RMS_INVALID_EXECUTION_SNAPSHOT");
            return;
        }
        var duration = EffectiveDuration(recipe,bound);
        var work = new ChamberWork(command.CommandId, 1, ChamberWorkKind.Process, recipe.RecipeId, request.Wafers,
            view.Now + duration, duration, false);
        PublishChamber(draft, EquipmentFacts.ProcessingStarted, equipment.Definition.Id,
            chamber with { Processing = ChamberProcessing.Processing, Work = work });
        ScheduleFinish(draft, equipment.Definition.Id, chamber.Definition.Id, work);
    }

    private void Finish(FinishChamberWork request, IReadView view, ITransitionDraft draft)
    {
        if (!TryFindChamber(view, draft, request.Equipment, request.Chamber, out var equipment, out var chamber))
            return;
        if (chamber.Work is not { } work || work.OperationId != request.OperationId ||
            work.Version != request.Version || work.Due != view.Now || work.IsPaused ||
            !equipment.CanAcceptWork || !chamber.IsUsable)
        {
            draft.Reject("Stale or ineligible chamber completion.");
            return;
        }

        if (work.Kind == ChamberWorkKind.Process &&
            ChamberEvidence(equipment, chamber, work.Wafers, _material.Read(view)) is { } invalid)
        {
            draft.Reject(invalid);
            return;
        }
        if (work.Kind == ChamberWorkKind.Service)
        {
            FinishService(view, draft, request.Equipment, chamber);
            return;
        }
        if (work.Kind == ChamberWorkKind.Setup)
        {
            PublishChamber(draft, EquipmentFacts.SetupCompleted, request.Equipment,
                chamber with { Setup = ChamberSetup.Ready, CurrentRecipe = work.RecipeId, Work = null }, work);
        }
        else
        {
            var recipe = FindRecipe(chamber, work.RecipeId)!;
            if (recipe.Phases is { } phases && work.PhaseIndex + 1 < phases.Length)
            {
                var next = phases[work.PhaseIndex + 1];
                var upcoming = work with
                {
                    PhaseIndex = work.PhaseIndex + 1, Version = checked(work.Version + 1),
                    Due = view.Now + next.Duration, Remaining = next.Duration
                };
                PublishChamber(draft, EquipmentFacts.ProcessingPhaseCompleted, request.Equipment, chamber with { Work = upcoming }, work);
                ScheduleFinish(draft, request.Equipment, request.Chamber, upcoming);
                return;
            }
            if (!FinishBatch(view, draft, request.Equipment, request.Chamber))
                return;
            PublishChamber(draft, EquipmentFacts.ProcessingCompleted, request.Equipment,
                chamber with { Processing = ChamberProcessing.Idle, Work = null }, work);
            RecordProcess(view, draft, equipment, chamber, work.Wafers.Length);
        }
        ContinueJob(view, draft, request.Equipment, work.OperationId, work.Wafers);
    }

    public const string OperatorCommand="equipment.operator-hold";
    public record OperatorRequest(EquipmentId Equipment,bool Pause);

    private void OperatorAction(OperatorRequest request,IReadView view,ITransitionDraft draft)
    {
        var id=request.Equipment;
        var jobs=ReadJobs(view,id);
        if (!_productionMode || Read(view,id) is not { CanAcceptWork:true, Control:EquipmentControl.Remote } tool ||
            tool.Environment!=null || jobs.Active is not { } active ||
            !jobs.ControlJobs.Any(c=>c.Id==active.ControlId && c.Status==ControlJobStatus.Running) ||
            tool.Chambers.SingleOrDefault(c=>c.Definition.Id==active.Chamber) is not { IsUsable:true,
                Work:{Kind:ChamberWorkKind.Process} work } chamber || active.Operation!=work.OperationId ||
            request.Pause==work.IsPaused || work.IsPaused!=work.OperatorHold ||
            (request.Pause && work.Due<=view.Now) || work.Version==long.MaxValue ||
            (!request.Pause && (work.Remaining.Microseconds<=0 || work.Remaining.Microseconds>long.MaxValue-view.Now.Microseconds)))
        {
            draft.Reject("Operator hold requires a matching active job, healthy remote tool and valid operation.");
            return;
        }
        var next=work with { OperatorHold=request.Pause, IsPaused=request.Pause, Version=work.Version+1,
            Remaining=request.Pause?TimeLeft(work.Due,view.Now):work.Remaining,
            Due=request.Pause?work.Due:view.Now+work.Remaining };
        PublishChamber(draft,request.Pause?EquipmentFacts.WorkPaused:EquipmentFacts.WorkResumed,id,
            chamber with { Work=next, Processing=request.Pause?ChamberProcessing.Paused:ChamberProcessing.Processing });
        if(!request.Pause)ScheduleFinish(draft,id,chamber.Definition.Id,next);
    }

    private void ChangeControl(SetEquipmentControl request, IReadView view, ITransitionDraft draft)
    {
        if (Read(view, request.Equipment) is not { } equipment || !Enum.IsDefined(request.Control) ||
            _productionMode && request.Control == EquipmentControl.Local && Moving(equipment, view))
        {
            draft.Reject("Unknown equipment or control state.");
            return;
        }
        if (request.Control == EquipmentControl.Remote &&
            RejectUnsafeUnlock(equipment with { Control = request.Control }, view, draft)) return;
        Publish(draft, EquipmentFacts.ControlChanged, request.Equipment, request);
        if (_productionMode && request.Control == EquipmentControl.Remote)
            ReconcileWork(new(request.Equipment, null, "Control restored"), equipment with { Control = request.Control }, view, draft, false);
    }

    private void ChangeMaintenance(SetEquipmentMaintenance request, IReadView view, ITransitionDraft draft)
    {
        var equipment = Read(view, request.Equipment);
        if (equipment is null || !Enum.IsDefined(request.Maintenance) ||
            request.Maintenance == EquipmentMaintenance.Active &&
            (Moving(equipment, view) || !_productionMode && ReadJobs(view, request.Equipment).Active is not null))
        {
            draft.Reject("Maintenance state cannot be changed while the equipment has active work.");
            return;
        }
        if (request.Maintenance == EquipmentMaintenance.Clear &&
            RejectUnsafeUnlock(equipment with { Maintenance = request.Maintenance }, view, draft)) return;
        Publish(draft, EquipmentFacts.MaintenanceChanged, request.Equipment, request);
        if (_productionMode && request.Maintenance == EquipmentMaintenance.Clear)
            ReconcileWork(new(request.Equipment, null, "Maintenance cleared"), equipment with { Maintenance = request.Maintenance }, view, draft, false);
    }

    private static bool Moving(EquipmentState tool, IReadView view)
    {
        if (IsSpecialBusy(ReadBehavior(view, tool.Definition.Id)) ||
            tool.Robots.Any(r => r.Transfer is { IsPaused: false }) ||
            tool.Chambers.Any(c => c.Work is { IsPaused: false })) return true;
        return ReadJobs(view, tool.Definition.Id).Active is { } job && job.Stage?.IsPaused != true &&
            !tool.Robots.Any(r => r.Transfer?.IsPaused == true) &&
            !tool.Chambers.Any(c => c.Work?.IsPaused == true);
    }

    private static bool TryFindChamber(IReadView view, ITransitionDraft draft,
        EquipmentId equipmentId, ChamberId chamberId, out EquipmentState equipment, out ChamberState chamber)
    {
        var found = Read(view, equipmentId);
        var target = found?.Chambers.FirstOrDefault(item => item.Definition.Id == chamberId);
        if (found is null || target is null)
        {
            draft.Reject("Unknown equipment or chamber.");
            equipment = null!;
            chamber = null!;
            return false;
        }
        equipment = found;
        chamber = target;
        return true;
    }

    private static bool CanStart(EquipmentState equipment, ChamberState chamber, ITransitionDraft draft)
    {
        if (equipment.CanAcceptWork && equipment.Control == EquipmentControl.Remote && chamber.IsUsable && chamber.Work is null)
            return true;
        draft.Reject("The equipment or chamber cannot accept work.");
        return false;
    }

    private static RecipeCapability? FindRecipe(ChamberState chamber, string recipeId) =>
        chamber.Definition.Recipes.FirstOrDefault(item => item.RecipeId == recipeId);

    private static bool HasValidRecipePhases(ImmutableArray<RecipePhase> phases, SimDuration duration)
    {
        if (phases.IsDefaultOrEmpty || phases.Any(item => item is null || string.IsNullOrWhiteSpace(item.Name) || item.Duration.Microseconds == 0) ||
            phases.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != phases.Length)
            return false;
        long remaining = duration.Microseconds;
        foreach (var phase in phases)
        {
            if (phase.Duration.Microseconds > remaining)
                return false;
            remaining -= phase.Duration.Microseconds;
        }
        return remaining == 0;
    }

    private static SimDuration EffectiveDuration(RecipeCapability recipe, RecipeSnapshot? bound) =>
        bound != null ? new SimDuration(bound.Body.DurationUs) :
        recipe.Phases is { } phases ? phases[0].Duration : recipe.ProcessingDuration;

    private static void PublishChamber(ITransitionDraft draft, string type, EquipmentId equipment, ChamberState chamber,
        ChamberWork? completed = null) => Publish(draft, type, equipment, new ChamberChanged(equipment, chamber, completed));

    private static void Publish<T>(ITransitionDraft draft, string type, EquipmentId equipment, T payload) =>
        draft.Publish(new FactDraft(type, 1, equipment.Value, "equipment", JsonSerializer.SerializeToElement(payload, WireJson)));

    private static void ScheduleFinish(ITransitionDraft draft, EquipmentId equipment, ChamberId chamber, ChamberWork work) =>
        Schedule(draft, EquipmentCommands.Finish, equipment,
            new FinishChamberWork(equipment, chamber, work.OperationId, work.Version), work.Due);

    private static void Schedule<T>(ITransitionDraft draft, string type, EquipmentId equipment, T payload, SimTime due)
    {
        var encoded = JsonSerializer.SerializeToElement(payload, WireJson);
        string id = $"{type}/{CanonicalJson.Hash(encoded)}";
        draft.ScheduleAt(new CommandEnvelope(id, type, 1, equipment.Value, "equipment", due, EventPhase.Completion, encoded), due);
    }

    private static bool IsChamberLocation(WaferLocation? location, EquipmentId equipment, ChamberId chamber) =>
        location is { Kind: WaferLocationKind.ChamberSlot } && location.Owner == equipment.Value && location.Position == chamber.Value;

    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false) }
    };
}
