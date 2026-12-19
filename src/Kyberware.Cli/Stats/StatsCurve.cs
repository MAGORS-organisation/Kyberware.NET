using System.Globalization;

using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// Which buckets of a time series the summary draws as a curve: the server's buckets are aligned in UTC, so the
/// first one may start before the period and count only part of a bucket; it is left out when there are others,
/// so the curve never shows an artificial dip. Of the rest the newest <see cref="MaxPoints"/> are drawn, so the
/// curve fits an 80-column terminal.
/// </summary>
internal static class StatsCurve
{
    /// <summary>The most buckets a curve draws.</summary>
    public const int MaxPoints = 36;

    /// <summary>The buckets to draw: without a leading partial bucket, the newest <see cref="MaxPoints"/>.</summary>
    /// <param name="points">Every bucket, oldest first.</param>
    /// <param name="from">The start of the counted period.</param>
    /// <returns>The buckets to draw, oldest first.</returns>
    public static IReadOnlyList<TimeSeriesPoint> Select(IReadOnlyList<TimeSeriesPoint> points, DateTimeOffset from)
    {
        ArgumentNullException.ThrowIfNull(points);

        int skip = LeadingPartial(points, from);
        int start = skip + Math.Max(0, points.Count - skip - MaxPoints);
        return [.. points.Skip(start)];
    }

    /// <summary>How many buckets are left once a leading partial bucket is left out.</summary>
    /// <param name="points">Every bucket, oldest first.</param>
    /// <param name="from">The start of the counted period.</param>
    /// <returns>The number of buckets that could be drawn.</returns>
    public static int Available(IReadOnlyList<TimeSeriesPoint> points, DateTimeOffset from)
    {
        ArgumentNullException.ThrowIfNull(points);
        return points.Count - LeadingPartial(points, from);
    }

    /// <summary>
    /// The header of the curve column: <c>Per &lt;grain&gt;</c> when every bucket that could be drawn is drawn, else
    /// <c>Last &lt;n&gt; &lt;grains&gt;</c>, for example <c>Last 36 hours</c>.
    /// </summary>
    /// <param name="grain">The grain of the series.</param>
    /// <param name="drawn">How many buckets are drawn.</param>
    /// <param name="available">How many could be drawn (<see cref="Available"/>).</param>
    /// <returns>The header.</returns>
    public static string Header(string grain, int drawn, int available)
    {
        ArgumentNullException.ThrowIfNull(grain);

        return drawn >= available
            ? "Per " + grain
            : "Last " + drawn.ToString(CultureInfo.InvariantCulture) + " " + StatsGrain.Plural(grain);
    }

    /// <summary>1 when the first of several buckets starts before the period, else 0.</summary>
    /// <param name="points">Every bucket, oldest first.</param>
    /// <param name="from">The start of the counted period.</param>
    /// <returns>The number of buckets to leave out at the start.</returns>
    private static int LeadingPartial(IReadOnlyList<TimeSeriesPoint> points, DateTimeOffset from) =>
        points.Count > 1 && points[0].Bucket < from ? 1 : 0;
}
