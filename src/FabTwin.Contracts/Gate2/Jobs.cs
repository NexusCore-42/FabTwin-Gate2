using System.Collections.Immutable;

namespace FabTwin.Contracts.Gate2;

public enum ProcessJobStatus { Created, Queued, Running, Completed, Aborted, Failed }
public enum ControlJobStatus { Queued, Running, Completed, Aborted, Failed }

public sealed record CreateProcessJob(string JobId, CarrierId Carrier, string RecipeId, ImmutableArray<WaferId> Wafers);
public sealed record CreateControlJob(string JobId, CarrierId Carrier, ImmutableArray<string> ProcessJobs);
public sealed record ControlJobRequest(string JobId);

public sealed record ProcessJobObservation(string JobId, ProcessJobStatus Status, CarrierId Carrier, string RecipeId,
    ImmutableArray<WaferId> Wafers, ImmutableArray<WaferId> Processed);
public sealed record JobObservation(EquipmentId Equipment, string JobId, ControlJobStatus Status, CarrierId Carrier,
    ImmutableArray<ProcessJobObservation> ProcessJobs, string? Reason, long Version);

public interface IJobRecipeValidator
{
    string? Validate(IReadView view, EquipmentId equipment, string recipeId);
}
