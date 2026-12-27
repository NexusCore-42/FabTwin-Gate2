using System.Collections.Immutable;
using FabTwin.Cim.Rtd;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.Cim.Mes;

public sealed record OperationDefinition(string Id, string EquipmentGroup, string RecipeId);
public sealed record RouteDefinition(string Id, int Revision, ImmutableArray<string> Products,
    ImmutableArray<OperationDefinition> Operations);
public sealed record LotDefinition(string Id, string Product, string RouteId, int RouteRevision, int Priority,
    SimTime ReleaseTime, CarrierId Carrier, ImmutableArray<WaferId> Wafers, SimTime? DueTime = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<SlotMapEntry>? ExpectedSlots { get; init; }
}

public sealed record CarrierManifest(string LotId, CarrierId Carrier, ImmutableArray<SlotMapEntry> Assignments,
    int Revision, SimTime CreatedAt, string Source, string CorrelationId, bool Valid);

public enum LotState { Created, Released, WaitingDispatch, InProduction, Completed, Held, Failed, Cancelled }

public sealed record ProductionLot(LotDefinition Definition, CarrierLocation Home, LotState Status, long Version,
    SimTime? ReleasedAt = null, SimTime? FinishedAt = null, string? CurrentVisitId = null,
    LotState? BeforeHold = null, string? Reason = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CarrierManifest? Manifest { get; init; }
}

public sealed record MesState(ImmutableArray<RouteDefinition> Routes, ImmutableArray<ProductionLot> Lots)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ScheduleSettings? Scheduling { get; init; }
    public ImmutableArray<OperationVisit> Visits { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<RecoveryCase>? RecoveryCases { get; init; }
    public ImmutableArray<ProductionTool> Tools { get; init; } = [];
    public ImmutableArray<DispatchDecision> Decisions { get; init; } = [];
    public ImmutableArray<DispatchCandidate> Waits { get; init; } = [];
    public ProductionTransportSettings? Transport { get; init; }
}

public sealed record ProductionTransportSettings(SimDuration Timeout, SimDuration PickupDelay, SimDuration DockDelay, SimDuration CompletionDelay);
public sealed record ConfigureMes(ImmutableArray<RouteDefinition> Routes, ImmutableArray<ProductionTool>? Tools = null,
    ProductionTransportSettings? Transport = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ScheduleSettings? Scheduling { get; init; }
}
public sealed record LotAction(string LotId, long? ExpectedVersion = null, string? Reason = null);

public static class MesCommands
{
    public const string Configure = "mes.configure";
    public const string Authorize = "mes.authorize-recovery";
    internal const string Verify = "mes.verify-recovery";
    public const string Admit = "mes.admit";
    public const string AdmitManual = "mes.admit-manual";
    public const string Release = "mes.release";
    public const string Hold = "mes.hold";
    public const string ReleaseHold = "mes.release-hold";
    public const string Cancel = "mes.cancel";
    internal const string OpenVisit = "mes.open-visit";
    internal const string Dispatch = "mes.dispatch";
    internal const string Advance = "mes.advance";
}
