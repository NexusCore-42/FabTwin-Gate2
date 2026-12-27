using System.Collections.Immutable;
using FabTwin.Cim.Mes;

namespace FabTwin.Cim.Rtd;

public record QueueLimit(string From, string To, long MaxUs, int WarningPercent, string Action);
public record Capability(string Tool, string Recipe, long ProcessUs, long SetupUs, int Maximum, int Minimum, long WaitUs, bool Partial);
public record MachineInterval(string Id, string Visit, string Tool, string Recipe, bool Setup, long Start,
    long? End, ImmutableArray<string> Wafers, long PausedUs = 0, long? PausedAt = null);
public record ScheduleSettings(string Policy, ImmutableArray<QueueLimit> Limits, long AgingUs)
{
    public ImmutableArray<Capability> Capabilities { get; init; } = [];
    public ImmutableArray<MachineInterval> Intervals { get; init; } = [];
    public static bool Supported(string policy) => policy is "FIFO" or "PRIORITY" or "SPT" or "EDD" or "FAB_BALANCED";

    public QueueLimit? Limit(MesState state, OperationVisit visit)
    {
        if (visit.Index == 0) return null;
        var prior = state.Visits.Single(v => v.LotId == visit.LotId && v.Index == visit.Index-1 && v.Status == VisitState.Completed);
        return Limits.SingleOrDefault(q => q.From == prior.OperationId && q.To == visit.OperationId);
    }

    public RankDetails Estimate(MesState state, ProductionLot lot, OperationVisit visit, string tool, string recipe, long now)
    {
        var spec = Capabilities.FirstOrDefault(c => c.Tool == tool && c.Recipe == recipe);
        var setup = Intervals.LastOrDefault(i => i.Tool == tool && i.Setup && i.End != null)?.Recipe == recipe ? 0 : spec?.SetupUs;
        var age = now - visit.ReadySince.Microseconds;
        var limit = Limit(state,visit);
        long? due = limit == null ? null : checked(visit.ReadySince.Microseconds + limit.MaxUs);
        var urgent = limit != null && age >= limit.MaxUs * limit.WarningPercent / 100.0;
        var batch = spec is { Maximum: > 1 };
        string? blocked = spec == null ? "unqualified-recipe"
            : batch && lot.Definition.Wafers.Length > spec!.Maximum ? "batch-capacity"
            : batch && lot.Definition.Wafers.Length < spec!.Minimum && (!spec.Partial || age < spec.WaitUs) ? "batch-wait"
            : null;
        return new(visit.ReadySince.Microseconds, lot.Definition.Priority, lot.Definition.DueTime?.Microseconds,
            spec == null ? null : checked(spec.ProcessUs * (batch ? 1 : lot.Definition.Wafers.Length)),
            setup, due, urgent, age >= AgingUs, recipe, blocked);
    }

    public IEnumerable<DispatchCandidate> Rank(IEnumerable<DispatchCandidate> input)
    {
        // Input already has the stable Gate 3B FIFO tie break. LINQ ordering is stable.
        return Policy switch
        {
            "FIFO" => input,
            "PRIORITY" => input.OrderByDescending(c => c.Rank!.Priority),
            "SPT" => input.OrderBy(c => c.Rank!.ProcessUs ?? long.MaxValue),
            "EDD" => input.OrderBy(c => !c.Rank!.Due.HasValue).ThenBy(c => c.Rank!.Due),
            "FAB_BALANCED" => input.OrderByDescending(c => c.Rank!.Aged)
                .ThenBy(c => c.Rank!.Aged ? c.Rank.Ready : long.MaxValue)
                .ThenByDescending(c => c.Rank!.Urgent).ThenByDescending(c => c.Rank!.Priority)
                .ThenBy(c => c.Rank!.SetupUs ?? long.MaxValue).ThenBy(c => c.Rank!.Due ?? long.MaxValue)
                .ThenBy(c => c.Rank!.ProcessUs ?? long.MaxValue),
            _ => throw new InvalidDataException("Unsupported RTD policy")
        };
    }
}
public record RankDetails(long Ready, int Priority, long? Due, long? ProcessUs, long? SetupUs,
    long? Deadline, bool Urgent, bool Aged, string Recipe, string? Blocked);
