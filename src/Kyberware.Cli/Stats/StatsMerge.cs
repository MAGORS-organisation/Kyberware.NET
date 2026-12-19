using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// Joins the answers of the parts of a counting plan (<see cref="StatsPlan.Parts"/>) into the numbers of the
/// whole counted period: totals summed with the server's rate rule, buckets merged by their start, breakdown
/// rows merged by their key and ranked as the server ranks them.
/// </summary>
internal static class StatsMerge
{
    /// <summary>The decimals of the server's conversion rate.</summary>
    private const int RateDecimals = 4;

    /// <summary>
    /// The totals of several parts: every count summed, attributed installs at most the installs, and the
    /// conversion rate as the server computes it: conversions per click, rounded half away from zero to four
    /// decimals, 0 without clicks. One part is returned as the server sent it.
    /// </summary>
    /// <param name="parts">The totals of the parts.</param>
    /// <returns>The totals.</returns>
    public static FunnelSummary Funnel(IReadOnlyList<FunnelSummary> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 1)
        {
            return parts[0];
        }

        long clicks = 0;
        long installs = 0;
        long attributed = 0;
        long conversions = 0;
        foreach (FunnelSummary part in parts)
        {
            clicks += part.Clicks;
            installs += part.Installs;
            attributed += part.Attributed;
            conversions += part.Conversions;
        }

        return new FunnelSummary(clicks, installs, Math.Min(attributed, installs), conversions, Rate(conversions, clicks));
    }

    /// <summary>
    /// The buckets of several parts: buckets with the same start summed (a week or a month that two parts
    /// share), oldest first. One part is returned as the server sent it.
    /// </summary>
    /// <param name="parts">The buckets of the parts, each oldest first.</param>
    /// <returns>The buckets.</returns>
    public static IReadOnlyList<TimeSeriesPoint> Points(IReadOnlyList<IReadOnlyList<TimeSeriesPoint>> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 1)
        {
            return parts[0];
        }

        // DateTimeOffset compares instants, so the same bucket written with another offset still matches.
        Dictionary<DateTimeOffset, TimeSeriesPoint> buckets = new();
        foreach (IReadOnlyList<TimeSeriesPoint> part in parts)
        {
            foreach (TimeSeriesPoint point in part)
            {
                buckets[point.Bucket] = buckets.TryGetValue(point.Bucket, out TimeSeriesPoint? seen)
                    ? seen with
                    {
                        Clicks = seen.Clicks + point.Clicks,
                        Installs = seen.Installs + point.Installs,
                        Conversions = seen.Conversions + point.Conversions,
                    }
                    : point;
            }
        }

        return [.. buckets.Values.OrderBy(point => point.Bucket)];
    }

    /// <summary>
    /// The rows of several parts: rows with the same key (ordinal) summed, a value absent only where every part
    /// left it out, ranked by clicks descending, then by key ascending (ordinal).
    /// </summary>
    /// <param name="parts">The rows of the parts.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<BreakdownRow> Breakdown(IReadOnlyList<IReadOnlyList<BreakdownRow>> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        Dictionary<string, BreakdownRow> rows = new(StringComparer.Ordinal);
        foreach (IReadOnlyList<BreakdownRow> part in parts)
        {
            foreach (BreakdownRow row in part)
            {
                rows[row.Key] = rows.TryGetValue(row.Key, out BreakdownRow? seen)
                    ? seen with
                    {
                        Clicks = seen.Clicks + row.Clicks,
                        Installs = seen.Installs + row.Installs,
                        Value = Sum(seen.Value, row.Value),
                    }
                    : row;
            }
        }

        return
        [
            .. rows.Values
                .OrderByDescending(row => row.Clicks)
                .ThenBy(row => row.Key, StringComparer.Ordinal),
        ];
    }

    /// <summary>The conversion rate as the server computes it.</summary>
    /// <param name="conversions">The conversions.</param>
    /// <param name="clicks">The clicks.</param>
    /// <returns>Conversions per click with four decimals; 0 without clicks.</returns>
    private static decimal Rate(long conversions, long clicks) =>
        clicks == 0
            ? 0.0000m
            : decimal.Round((decimal)conversions / clicks, RateDecimals, MidpointRounding.AwayFromZero) + 0.0000m;

    /// <summary>The sum of two values, absent only when both are.</summary>
    /// <param name="first">The first value, or <see langword="null"/>.</param>
    /// <param name="second">The second value, or <see langword="null"/>.</param>
    /// <returns>The sum.</returns>
    private static decimal? Sum(decimal? first, decimal? second) =>
        first is decimal a ? (second is decimal b ? a + b : a) : second;
}
