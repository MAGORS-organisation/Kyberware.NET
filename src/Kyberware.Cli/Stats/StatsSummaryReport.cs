using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The document <c>kyberware stats summary</c> writes in JSON and YAML: the counted period in UTC, the grain,
/// the filters, the totals and every bucket, the comparison period, the attribution quality and every channel.
/// </summary>
internal sealed record StatsSummaryReport
{
    /// <summary>The start of the counted period, in UTC.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>The end of the counted period (exclusive), in UTC.</summary>
    public required DateTimeOffset To { get; init; }

    /// <summary><see langword="true"/> when the period is counted in whole UTC days; left out otherwise.</summary>
    public required bool? UtcDays { get; init; }

    /// <summary>The grain of <see cref="Points"/>.</summary>
    public required string Grain { get; init; }

    /// <summary>The filters as sent.</summary>
    public required StatsFilters Filters { get; init; }

    /// <summary>The totals of the period.</summary>
    public required FunnelSummary Totals { get; init; }

    /// <summary>Every bucket, a leading partial one included, oldest first.</summary>
    public required IReadOnlyList<TimeSeriesPoint> Points { get; init; }

    /// <summary>The comparison period and its totals.</summary>
    public required StatsPreviousPeriod Previous { get; init; }

    /// <summary>The attribution quality of the period, as the server sent it.</summary>
    public required AttributionQualityResponse Quality { get; init; }

    /// <summary>Every channel, ranked by clicks, with its share of the clicks.</summary>
    public required IReadOnlyList<StatsBreakdownRow> Channels { get; init; }
}
