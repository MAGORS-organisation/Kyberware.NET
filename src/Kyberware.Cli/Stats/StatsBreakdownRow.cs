using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// One row of a breakdown in the documents: <c>{"key", "clicks", "installs", "values", "values_truncated", "share"}</c>, the key as the
/// server sent it and the share of the clicks of every row.
/// </summary>
internal sealed record StatsBreakdownRow
{
    /// <summary>The value of the dimension, for example a country code, a channel or a link id.</summary>
    public required string Key { get; init; }

    /// <summary>The clicks.</summary>
    public required long Clicks { get; init; }

    /// <summary>The installs whose click is counted in this row.</summary>
    public required long Installs { get; init; }

    /// <summary>The summed conversion values, one amount for each currency, with the server's scale; empty when there was none.</summary>
    public required IReadOnlyList<CurrencyAmount> Values { get; init; }

    /// <summary><see langword="true"/> when the server left amounts out of <see cref="Values"/>; left out otherwise.</summary>
    public bool? ValuesTruncated { get; init; }

    /// <summary>The share of the clicks of every row, with four decimals.</summary>
    public required decimal Share { get; init; }

    /// <summary>The document row of a row the server sent.</summary>
    /// <param name="row">The row.</param>
    /// <param name="totalClicks">The clicks of every row, the base of the share.</param>
    /// <returns>The document row.</returns>
    public static StatsBreakdownRow From(BreakdownRow row, long totalClicks)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new StatsBreakdownRow
        {
            Key = row.Key,
            Clicks = row.Clicks,
            Installs = row.Installs,
            Values = row.Values,
            ValuesTruncated = row.ValuesTruncated,
            Share = StatsFormat.Share(row.Clicks, totalClicks),
        };
    }
}
