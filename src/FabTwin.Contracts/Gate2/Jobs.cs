using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace FabTwin.Contracts.Gate2;

public enum ProcessJobStatus { Created, Queued, Running, Completed, Aborted, Failed }
public enum ControlJobStatus { Queued, Running, Completed, Aborted, Failed }

public sealed record CreateProcessJob(string JobId, CarrierId Carrier, string RecipeId, ImmutableArray<WaferId> Wafers);
public sealed record CreateControlJob(string JobId, CarrierId Carrier, ImmutableArray<string> ProcessJobs);
public sealed record ControlJobRequest(string JobId);

public sealed record ProcessJobObservation(string JobId, ProcessJobStatus Status, CarrierId Carrier, string RecipeId,
    ImmutableArray<WaferId> Wafers, ImmutableArray<WaferId> Processed)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<string>? ProcessingRuns { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? Batch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecipeSnapshot? Snapshot { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<WaferId>? Interrupted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CreatedBy { get; init; }
}
public sealed record JobObservation(EquipmentId Equipment, string JobId, ControlJobStatus Status, CarrierId Carrier,
    ImmutableArray<ProcessJobObservation> ProcessJobs, string? Reason, long Version)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JobSource? Source { get; init; }
}

public sealed record JobSource(string CreatedBy, string? StartedBy, SimTime ObservedAt);
public sealed record AlarmObservation(EquipmentId Equipment, ChamberId? Chamber, string Cause, bool Active,
    long Version, SimTime ObservedAt);

public interface IJobRecipeValidator
{
    string? Validate(IReadView view, EquipmentId equipment, string recipeId);
}
