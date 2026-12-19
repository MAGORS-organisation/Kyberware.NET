using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The document <c>kyberware stats funnel</c> writes in JSON and YAML: <c>{"from", "to", "utc_days"?, "filters",
/// "funnel"}</c>, and in CSV one row.
/// </summary>
internal sealed record StatsFunnelReport
{
    /// <summary>The start of the counted period, in UTC.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>The end of the counted period (exclusive), in UTC.</summary>
    public required DateTimeOffset To { get; init; }

    /// <summary><see langword="true"/> when the period is counted in whole UTC days; left out otherwise.</summary>
    public required bool? UtcDays { get; init; }

    /// <summary>The filters as sent.</summary>
    public required StatsFilters Filters { get; init; }

    /// <summary>The funnel of the period.</summary>
    public required FunnelSummary Funnel { get; init; }
}
