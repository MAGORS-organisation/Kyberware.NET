using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>The time series of a counted period: the buckets and totals of every part, merged.</summary>
/// <param name="Grain">The grain asked for.</param>
/// <param name="Points">Every bucket, merged by its start (<see cref="StatsMerge.Points"/>), oldest first.</param>
/// <param name="Totals">The totals of the whole period (<see cref="StatsMerge.Funnel"/>).</param>
/// <param name="PartTotals">The totals of each part, in the order of <see cref="StatsPlan.Parts"/>.</param>
internal sealed record StatsSeries(
    string Grain,
    IReadOnlyList<TimeSeriesPoint> Points,
    FunnelSummary Totals,
    IReadOnlyList<FunnelSummary> PartTotals);
