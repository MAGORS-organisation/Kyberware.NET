using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>The columns and rows of <c>kyberware stats quality</c>: the groups, the methods and the CSV.</summary>
internal static class QualityColumns
{
    /// <summary>The columns of the groups: <c>Match</c>, <c>Installs</c> (right) and <c>Share</c>.</summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<QualityGroup>> Groups() =>
    [
        new("Match", group => group.Match),
        new("Installs", group => DisplayFormat.Count(group.Installs), AlignRight: true),
        new("Share", group => group.Share),
    ];

    /// <summary>The columns of the methods: <c>Method</c>, <c>Installs</c> (right) and <c>Mean confidence</c> (right).</summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<MatchMethod>> Methods() =>
    [
        new("Method", method => method.Method),
        new("Installs", method => DisplayFormat.Count(method.Installs), AlignRight: true),
        new("Mean confidence", method => StatsFormat.Confidence(method.Confidence), AlignRight: true),
    ];

    /// <summary>
    /// The CSV columns, one row per method: <c>from,to,match_type,group,count,average_confidence</c>, the period in
    /// UTC on every row and the group the server counts the method in.
    /// </summary>
    /// <param name="counted">The counted period.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<MatchTypeSummary>> Csv(TimeWindow counted)
    {
        ArgumentNullException.ThrowIfNull(counted);

        string from = StatsFormat.Instant(counted.From);
        string to = StatsFormat.Instant(counted.To);
        return
        [
            new("from", _ => from),
            new("to", _ => to),
            new("match_type", summary => summary.MatchType),
            new("group", summary => StatsQuality.Group(summary.MatchType)),
            new("count", summary => StatsFormat.Raw(summary.Count)),
            new("average_confidence", summary => StatsFormat.Raw(summary.AverageConfidence)),
        ];
    }

    /// <summary>
    /// The three groups: <c>With certainty</c>, <c>Estimated</c> and <c>Not matched</c>, the bars relative to the
    /// largest group and the shares of their total.
    /// </summary>
    /// <param name="quality">The attribution quality.</param>
    /// <param name="glyphs">The characters of the bars (<see cref="CliContext.Charts"/>).</param>
    /// <returns>The groups.</returns>
    public static IReadOnlyList<QualityGroup> GroupRows(AttributionQualityResponse quality, ChartGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(quality);
        ArgumentNullException.ThrowIfNull(glyphs);

        long total = Total(quality);
        long largest = Math.Max(quality.Deterministic, Math.Max(quality.Probabilistic, quality.Unmatched));
        return
        [
            Group("With certainty", quality.Deterministic, largest, total, glyphs),
            Group("Estimated", quality.Probabilistic, largest, total, glyphs),
            Group("Not matched", quality.Unmatched, largest, total, glyphs),
        ];
    }

    /// <summary>The methods in the server's order, named for people.</summary>
    /// <param name="quality">The attribution quality.</param>
    /// <returns>The methods.</returns>
    public static IReadOnlyList<MatchMethod> MethodRows(AttributionQualityResponse quality)
    {
        ArgumentNullException.ThrowIfNull(quality);
        return [.. quality.ByMatchType.Select(summary => new MatchMethod(StatsQuality.MethodName(summary.MatchType), summary.Count, summary.AverageConfidence))];
    }

    /// <summary>The installs counted: matched with certainty, estimated and not matched together.</summary>
    /// <param name="quality">The attribution quality.</param>
    /// <returns>The total.</returns>
    public static long Total(AttributionQualityResponse quality)
    {
        ArgumentNullException.ThrowIfNull(quality);
        return quality.Deterministic + quality.Probabilistic + quality.Unmatched;
    }

    /// <summary>One group.</summary>
    /// <param name="match">The group's name.</param>
    /// <param name="installs">Its installs.</param>
    /// <param name="largest">The installs of the largest group.</param>
    /// <param name="total">The installs of every group.</param>
    /// <param name="glyphs">The characters of the bar.</param>
    /// <returns>The group.</returns>
    private static QualityGroup Group(string match, long installs, long largest, long total, ChartGlyphs glyphs) =>
        new(match, installs, StatsFormat.ShareCell(StatsFormat.Relative(installs, largest), StatsFormat.Share(installs, total), glyphs));
}
