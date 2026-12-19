using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The change of a number against the comparison period, as <c>stats summary</c> shows it: <c>▲</c> or
/// <c>▼</c> with a percentage for counts and with percentage points for the conversion rate, <c>new</c> where
/// the comparison period counted nothing, and <c>no change</c>. No colors: the arrows carry the direction.
/// </summary>
internal static class StatsChange
{
    /// <summary>The change of two equal numbers.</summary>
    public const string NoChange = "no change";

    /// <summary>The change from nothing, where a percentage is undefined.</summary>
    public const string New = "new";

    /// <summary>The mark of a rise.</summary>
    private const string Up = "▲ ";

    /// <summary>The mark of a fall.</summary>
    private const string Down = "▼ ";

    /// <summary>The change of a count: <c>no change</c>, <c>new</c>, or <c>▲ 12.4%</c> and <c>▼ 3.0%</c>.</summary>
    /// <param name="current">The count of the period.</param>
    /// <param name="previous">The count of the comparison period.</param>
    /// <returns>The text.</returns>
    public static string Count(long current, long previous)
    {
        if (current == previous)
        {
            return NoChange;
        }

        if (previous == 0)
        {
            return New;
        }

        decimal change = Math.Abs((decimal)current - previous) / Math.Abs((decimal)previous);
        return (current > previous ? Up : Down) + DisplayFormat.Percent(change);
    }

    /// <summary>
    /// The change of the conversion rate: <c>new</c> when the comparison period had no clicks and this one has,
    /// <c>no change</c> when neither has or the rates are equal, else <c>▲ 0.2 points</c> or <c>▼ 0.2 points</c>.
    /// </summary>
    /// <param name="current">The totals of the period.</param>
    /// <param name="previous">The totals of the comparison period.</param>
    /// <returns>The text.</returns>
    public static string Rate(FunnelSummary current, FunnelSummary previous)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);

        if (previous.Clicks == 0)
        {
            return current.Clicks > 0 ? New : NoChange;
        }

        if (current.ConversionRate == previous.ConversionRate)
        {
            return NoChange;
        }

        return (current.ConversionRate > previous.ConversionRate ? Up : Down)
            + StatsFormat.Points(current.ConversionRate - previous.ConversionRate);
    }
}
