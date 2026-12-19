using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>The columns and steps of <c>kyberware stats funnel</c>.</summary>
internal static class FunnelColumns
{
    /// <summary>The table columns: <c>Step</c>, <c>Count</c> (right) and <c>Rate</c>.</summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<FunnelStep>> Table() =>
    [
        new("Step", step => step.Step),
        new("Count", step => DisplayFormat.Count(step.Count), AlignRight: true),
        new("Rate", step => step.Rate),
    ];

    /// <summary>
    /// The CSV columns, one row per report: <c>from,to,clicks,installs,attributed,conversions,conversion_rate</c>,
    /// the counted period in UTC.
    /// </summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<StatsFunnelReport>> Csv() =>
    [
        new("from", report => StatsFormat.Instant(report.From)),
        new("to", report => StatsFormat.Instant(report.To)),
        new("clicks", report => StatsFormat.Raw(report.Funnel.Clicks)),
        new("installs", report => StatsFormat.Raw(report.Funnel.Installs)),
        new("attributed", report => StatsFormat.Raw(report.Funnel.Attributed)),
        new("conversions", report => StatsFormat.Raw(report.Funnel.Conversions)),
        new("conversion_rate", report => StatsFormat.Raw(report.Funnel.ConversionRate)),
    ];

    /// <summary>
    /// The four steps: clicks with the bar alone, installs <c>of clicks</c>, attributed installs <c>of installs</c>
    /// and conversions <c>of clicks</c> (the server's conversion rate); a rate whose base is 0 is left out. The bars
    /// are relative to the largest count.
    /// </summary>
    /// <param name="funnel">The funnel.</param>
    /// <param name="glyphs">The characters of the bars (<see cref="CliContext.Charts"/>).</param>
    /// <returns>The steps.</returns>
    public static IReadOnlyList<FunnelStep> Steps(FunnelSummary funnel, ChartGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(funnel);
        ArgumentNullException.ThrowIfNull(glyphs);

        long largest = Math.Max(Math.Max(funnel.Clicks, funnel.Installs), Math.Max(funnel.Attributed, funnel.Conversions));
        decimal? installRate = funnel.Clicks > 0 ? (decimal)funnel.Installs / funnel.Clicks : null;
        decimal? attributedRate = funnel.Installs > 0 ? (decimal)funnel.Attributed / funnel.Installs : null;
        decimal? conversionRate = funnel.Clicks > 0 ? funnel.ConversionRate : null;
        return
        [
            new("Clicks", funnel.Clicks, StatsFormat.RateCell(StatsFormat.Relative(funnel.Clicks, largest), null, string.Empty, glyphs)),
            new("Installs", funnel.Installs, StatsFormat.RateCell(StatsFormat.Relative(funnel.Installs, largest), installRate, "of clicks", glyphs)),
            new(
                "Attributed",
                funnel.Attributed,
                StatsFormat.RateCell(StatsFormat.Relative(funnel.Attributed, largest), attributedRate, "of installs", glyphs)),
            new(
                "Conversions",
                funnel.Conversions,
                StatsFormat.RateCell(StatsFormat.Relative(funnel.Conversions, largest), conversionRate, "of clicks", glyphs)),
        ];
    }
}
