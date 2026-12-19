using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>
/// The four rows of the summary table: clicks, installs and conversions with their totals, curves and changes,
/// and the API's conversion rate (conversions per click) with its change in points.
/// </summary>
internal static class SummaryRows
{
    /// <summary>Builds the rows.</summary>
    /// <param name="current">The totals of the period.</param>
    /// <param name="previous">The totals of the comparison period.</param>
    /// <param name="curve">The buckets to draw (<see cref="StatsCurve.Select"/>), oldest first.</param>
    /// <param name="glyphs">The characters of the sparklines (<see cref="CliContext.Charts"/>).</param>
    /// <returns>The rows: <c>Clicks</c>, <c>Installs</c>, <c>Conversions</c>, <c>Conversion rate</c>.</returns>
    public static IReadOnlyList<SummaryRow> Build(
        FunnelSummary current,
        FunnelSummary previous,
        IReadOnlyList<TimeSeriesPoint> curve,
        ChartGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(glyphs);

        return
        [
            new("Clicks", DisplayFormat.Count(current.Clicks), Sparkline(curve, point => point.Clicks, glyphs), StatsChange.Count(current.Clicks, previous.Clicks)),
            new("Installs", DisplayFormat.Count(current.Installs), Sparkline(curve, point => point.Installs, glyphs), StatsChange.Count(current.Installs, previous.Installs)),
            new(
                "Conversions",
                DisplayFormat.Count(current.Conversions),
                Sparkline(curve, point => point.Conversions, glyphs),
                StatsChange.Count(current.Conversions, previous.Conversions)),
            new("Conversion rate", DisplayFormat.Percent(current.ConversionRate), string.Empty, StatsChange.Rate(current, previous)),
        ];
    }

    /// <summary>The sparkline of one count of the buckets, one character per bucket.</summary>
    /// <param name="curve">The buckets.</param>
    /// <param name="count">Reads the count of a bucket.</param>
    /// <param name="glyphs">The characters.</param>
    /// <returns>The sparkline.</returns>
    private static string Sparkline(IReadOnlyList<TimeSeriesPoint> curve, Func<TimeSeriesPoint, long> count, ChartGlyphs glyphs) =>
        UnicodeChart.Sparkline([.. curve.Select(count)], curve.Count, glyphs);
}
