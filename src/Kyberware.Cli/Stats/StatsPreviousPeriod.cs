using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>The comparison period of <c>stats summary</c> in its documents: <c>{"from", "to", "utc_days"?, "totals"}</c>.</summary>
internal sealed record StatsPreviousPeriod
{
    /// <summary>The start of the counted comparison period, in UTC.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>The end of the counted comparison period (exclusive), in UTC.</summary>
    public required DateTimeOffset To { get; init; }

    /// <summary><see langword="true"/> when it is counted in whole UTC days; left out otherwise.</summary>
    public required bool? UtcDays { get; init; }

    /// <summary>The totals of the comparison period.</summary>
    public required FunnelSummary Totals { get; init; }
}
