using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>The columns of <c>kyberware stats summary</c>: its table, its channel section and its CSV.</summary>
internal static class SummaryColumns
{
    /// <summary>The table columns: the metric, <c>Total</c> (right), the curve and <c>Change</c>.</summary>
    /// <param name="curveHeader">The header of the curve, for example <c>Per day</c> (<see cref="StatsCurve.Header"/>).</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<SummaryRow>> Table(string curveHeader)
    {
        ArgumentNullException.ThrowIfNull(curveHeader);

        return
        [
            new(string.Empty, row => row.Label),
            new("Total", row => row.Total, AlignRight: true),
            new(curveHeader, row => row.Curve),
            new("Change", row => row.Change),
        ];
    }

    /// <summary>The columns of the channel section: <c>Channel</c>, <c>Clicks</c> (right) and <c>Share</c>.</summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<ShareRow>> Channels() =>
    [
        new("Channel", row => row.Label),
        new("Clicks", row => DisplayFormat.Count(row.Clicks), AlignRight: true),
        new("Share", row => row.Share),
    ];

    /// <summary>
    /// The CSV columns: <c>from,to,previous_from,previous_to,metric,total,previous</c>, the two periods in UTC on
    /// every row, so appended runs keep their periods.
    /// </summary>
    /// <param name="counted">The counted period.</param>
    /// <param name="previous">The counted comparison period.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<MetricRow>> Csv(TimeWindow counted, TimeWindow previous)
    {
        ArgumentNullException.ThrowIfNull(counted);
        ArgumentNullException.ThrowIfNull(previous);

        string from = StatsFormat.Instant(counted.From);
        string to = StatsFormat.Instant(counted.To);
        string previousFrom = StatsFormat.Instant(previous.From);
        string previousTo = StatsFormat.Instant(previous.To);
        return
        [
            new("from", _ => from),
            new("to", _ => to),
            new("previous_from", _ => previousFrom),
            new("previous_to", _ => previousTo),
            new("metric", row => row.Metric),
            new("total", row => row.Total),
            new("previous", row => row.Previous),
        ];
    }

    /// <summary>
    /// The rows of the CSV: <c>clicks</c>, <c>installs</c>, <c>attributed</c>, <c>conversions</c> and
    /// <c>conversion_rate</c>, the rate as a decimal.
    /// </summary>
    /// <param name="current">The totals of the period.</param>
    /// <param name="previous">The totals of the comparison period.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<MetricRow> Metrics(FunnelSummary current, FunnelSummary previous)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);

        return
        [
            new("clicks", StatsFormat.Raw(current.Clicks), StatsFormat.Raw(previous.Clicks)),
            new("installs", StatsFormat.Raw(current.Installs), StatsFormat.Raw(previous.Installs)),
            new("attributed", StatsFormat.Raw(current.Attributed), StatsFormat.Raw(previous.Attributed)),
            new("conversions", StatsFormat.Raw(current.Conversions), StatsFormat.Raw(previous.Conversions)),
            new("conversion_rate", StatsFormat.Raw(current.ConversionRate), StatsFormat.Raw(previous.ConversionRate)),
        ];
    }
}
