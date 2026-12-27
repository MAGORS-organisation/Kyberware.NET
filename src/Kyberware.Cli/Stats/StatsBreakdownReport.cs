namespace Kyberware.Cli.Stats;

/// <summary>
/// The document <c>kyberware stats breakdown</c> writes in JSON and YAML: the counted period in UTC, the filters,
/// the dimension, how many rows there are and whether they are surely all, the sums, and the rows shown.
/// </summary>
internal sealed record StatsBreakdownReport
{
    /// <summary>The start of the counted period, in UTC.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>The end of the counted period (exclusive), in UTC.</summary>
    public required DateTimeOffset To { get; init; }

    /// <summary><see langword="true"/> when the period is counted in whole UTC days; left out otherwise.</summary>
    public required bool? UtcDays { get; init; }

    /// <summary>The filters as sent.</summary>
    public required StatsFilters Filters { get; init; }

    /// <summary>The API name of the dimension.</summary>
    public required string Dimension { get; init; }

    /// <summary>How many rows the server returned, merged. Not all of them are in <see cref="Rows"/>.</summary>
    public required int RowCount { get; init; }

    /// <summary>Whether the rows are surely all there are (<see cref="StatsBreakdown.Complete"/>).</summary>
    public required bool Complete { get; init; }

    /// <summary>The clicks of every row.</summary>
    public required long Clicks { get; init; }

    /// <summary>The installs of every row.</summary>
    public required long Installs { get; init; }

    /// <summary>The rows shown: the first <c>--limit</c>.</summary>
    public required IReadOnlyList<StatsBreakdownRow> Rows { get; init; }
}
