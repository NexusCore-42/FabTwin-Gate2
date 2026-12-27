using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Equipment;

public enum EquipmentHealth { Up, Degraded, Down }
public enum EquipmentControl { Local, Remote }
public enum EquipmentProcessing { Idle, SettingUp, Processing, Paused }
public enum EquipmentMaintenance { Clear, Active }
public enum ChamberAvailability { Enabled, Disabled }
public enum ChamberProcessing { Idle, Processing, Paused }
public enum ChamberSetup { Unconfigured, Changing, Ready, Interrupted }
public enum ChamberFault { Clear, Active }
public enum PortAccessMode { Automatic, Manual }
public enum PortTransferReadiness { Ready, Busy, Blocked }
public enum PortRecovery { Clear, Required }
public enum CarrierPresence { Absent, Detected }
public enum ChamberWorkKind { Setup, Process, Service }

public sealed record RecipePhase(string Name, SimDuration Duration);
public sealed record RecipeCapability(string RecipeId, SimDuration SetupDuration, SimDuration ProcessingDuration,
    ImmutableArray<RecipePhase>? Phases = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WaferBatch? Batch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecipeWindow? Window { get; init; }
}
public record RecipeWindow(long MinUs, long MaxUs);
public record WaferBatch(int Minimum, int Maximum, long WaitUs, bool Partial);
public sealed record ChamberDefinition(ChamberId Id, int Capacity, ImmutableArray<RecipeCapability> Recipes);
public enum ReaderQuality { Good, Failed, Unknown, Stale }
public sealed record PortSensor(ReaderQuality Quality = ReaderQuality.Good, string? ReportedId = null,
    ImmutableArray<int>? ReportedSlots = null, bool IdentifyWafers = false);
public sealed record LoadPortDefinition(LoadPortId Id, PortAccessMode AccessMode = PortAccessMode.Automatic)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PortSensor? Sensor { get; init; }
}
public sealed record RobotDefinition(RobotId Id, int EndEffectors, SimDuration TransferDuration)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? TrajectorySegments { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Vacuum { get; init; }
}
public sealed record PositionModuleDefinition(string Id, WaferLocationKind Kind, int Capacity)
{
    // Opt in to the serial wafer path. Passive storage retains its original contract.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SimDuration? StageDuration { get; init; }
}

public sealed record EquipmentDefinition(
    EquipmentId Id,
    ImmutableArray<ChamberDefinition> Chambers,
    ImmutableArray<LoadPortDefinition> LoadPorts,
    ImmutableArray<RobotDefinition> Robots,
    ImmutableArray<PositionModuleDefinition> Modules,
    ImmutableArray<string> RecipeIds, EquipmentBehavior? Behavior = null);

public sealed record ChamberWork(
    string OperationId, long Version, ChamberWorkKind Kind, string RecipeId, ImmutableArray<WaferId> Wafers,
    SimTime Due, SimDuration Remaining, bool IsPaused, int PhaseIndex = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OperatorHold { get; init; }
}

public sealed record ChamberState(
    ChamberDefinition Definition, ChamberAvailability Availability, ChamberProcessing Processing,
    ChamberSetup Setup, string? CurrentRecipe, ImmutableArray<string> Faults, ChamberWork? Work)
{
    public ChamberFault Fault => Faults.IsEmpty ? ChamberFault.Clear : ChamberFault.Active;
    public bool IsUsable => Availability == ChamberAvailability.Enabled && Fault == ChamberFault.Clear;
}

public sealed record LoadPortState(
    LoadPortDefinition Definition, string? ReservationId,
    PortTransferReadiness Readiness, PortAccessMode AccessMode, PortRecovery Recovery,
    CarrierId? HandoffCarrier = null, bool HandoffUnloading = false, bool TransferConfirmed = false);

public sealed record LoadPortObservation(LoadPortState Port, CarrierId? Occupant, CarrierPresence Presence);

public sealed record WaferTransfer(
    string OperationId, WaferId Wafer, WaferLocation Effector, WaferLocation Destination, string ReservationId,
    long Version, long WaferVersion, SimTime Due, SimDuration Remaining, bool IsPaused)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EngineeringHold { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WaferLocation? Source { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CustodyUnverified { get; init; }
}

public sealed record RobotState(RobotDefinition Definition, WaferTransfer? Transfer);

public sealed record EquipmentState(
    EquipmentDefinition Definition, EquipmentControl Control, EquipmentMaintenance Maintenance,
    ImmutableArray<string> Faults, ImmutableArray<ChamberState> Chambers,
    ImmutableArray<LoadPortState> LoadPorts, ImmutableArray<RobotState> Robots)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<FaultInstance>? FaultHistory { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LockEnvironment? Environment { get; init; }
    public static string Key(EquipmentId id) => $"equipment/{id.Value}";

    public EquipmentHealth Health => !Faults.IsEmpty || !Chambers.Any(chamber => chamber.IsUsable)
        ? EquipmentHealth.Down
        : Chambers.All(chamber => chamber.IsUsable) ? EquipmentHealth.Up : EquipmentHealth.Degraded;

    public EquipmentProcessing Processing => Chambers.Any(chamber => chamber.Processing == ChamberProcessing.Processing)
        ? EquipmentProcessing.Processing
        : Chambers.Any(chamber => chamber.Setup == ChamberSetup.Changing) ? EquipmentProcessing.SettingUp
        : Chambers.Any(chamber => chamber.Work?.IsPaused == true) ? EquipmentProcessing.Paused : EquipmentProcessing.Idle;

    public bool CanAcceptWork => Health != EquipmentHealth.Down && Maintenance == EquipmentMaintenance.Clear;

    internal static EquipmentState Create(EquipmentDefinition definition) => new(
        definition, EquipmentControl.Remote, EquipmentMaintenance.Clear, [],
        [.. definition.Chambers.Select(chamber => new ChamberState(chamber, ChamberAvailability.Enabled,
            ChamberProcessing.Idle, ChamberSetup.Unconfigured, null, [], null))],
        [.. definition.LoadPorts.Select(port => new LoadPortState(port, null,
            PortTransferReadiness.Ready, port.AccessMode, PortRecovery.Clear))],
        [.. definition.Robots.Select(robot => new RobotState(robot, null))])
        { Environment = definition.Robots.Any(r => r.Vacuum) ? new LockEnvironment() : null };
}

public sealed record SetupChamber(EquipmentId Equipment, ChamberId Chamber, string RecipeId);

public sealed record StartProcessing(EquipmentId Equipment, ChamberId Chamber, string RecipeId, ImmutableArray<WaferId> Wafers);

public sealed record FinishChamberWork(EquipmentId Equipment, ChamberId Chamber, string OperationId, long Version);

public sealed record SetFault(EquipmentId Equipment, ChamberId? Chamber, string Cause)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FaultDecision? Decision { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RecoveryReason { get; init; }
}

public sealed record TransferWafer(
    EquipmentId Equipment, RobotId Robot, int EffectorSlot, WaferId Wafer, WaferLocation From, WaferLocation To);

public sealed record FinishWaferTransfer(EquipmentId Equipment, RobotId Robot, string OperationId, long Version);

public sealed record SetEquipmentControl(EquipmentId Equipment, EquipmentControl Control);

public sealed record SetEquipmentMaintenance(EquipmentId Equipment, EquipmentMaintenance Maintenance);

public static class EquipmentCommands
{
    public const string Configure = "equipment.configure";
    public const string Setup = "equipment.setup";
    public const string Start = "equipment.start";
    public const string Finish = "equipment.finish";
    public const string Fault = "equipment.fault";
    public const string Recover = "equipment.recover";
    public const string BeginTransfer = "equipment.begin-transfer";
    public const string CompleteTransfer = "equipment.complete-transfer";
    internal const string SampleTransfer = "equipment.sample-transfer";
    public const string ChangeControl = "equipment.change-control";
    public const string ChangeMaintenance = "equipment.change-maintenance";
}

public static class EquipmentFacts
{
    public const string Configured = "EquipmentConfigured";
    public const string SetupStarted = "ChamberSetupStarted";
    public const string SetupCompleted = "ChamberSetupCompleted";
    public const string ProcessingStarted = "ProcessingStarted";
    public const string ProcessingPhaseCompleted = "ProcessingPhaseCompleted";
    public const string ProcessingCompleted = "ProcessingCompleted";
    public const string ChamberFaultRaised = "ChamberFaultRaised";
    public const string ChamberFaultCleared = "ChamberFaultCleared";
    public const string WorkPaused = "ChamberWorkPaused";
    public const string WorkResumed = "ChamberWorkResumed";
    public const string EquipmentFaultChanged = "EquipmentFaultChanged";
    public const string WaferTransferStarted = "RobotWaferTransferStarted";
    public const string WaferTransferCompleted = "RobotWaferTransferCompleted";
    public const string WaferTransferPaused = "RobotWaferTransferPaused";
    public const string WaferTransferResumed = "RobotWaferTransferResumed";
    public const string TransferProgress = "RobotTransferProgress";
    public const string ControlChanged = "EquipmentControlChanged";
    public const string MaintenanceChanged = "EquipmentMaintenanceChanged";
}

public sealed record ChamberChanged(EquipmentId Equipment, ChamberState Chamber, ChamberWork? CompletedWork = null);
public sealed record RobotChanged(EquipmentId Equipment, RobotState Robot, WaferTransfer? CompletedTransfer = null);
public sealed record EquipmentFaultsChanged(EquipmentId Equipment, ImmutableArray<string> Faults);
