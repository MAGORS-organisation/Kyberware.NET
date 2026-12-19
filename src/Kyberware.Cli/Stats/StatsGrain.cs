using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The bucket sizes of a time series: <c>hour</c>, <c>day</c>, <c>week</c> and <c>month</c>, in UTC (weeks start on
/// Monday), and the size <c>stats summary</c> picks when <c>--grain</c> is not given.
/// </summary>
internal static class StatsGrain
{
    /// <summary>One bucket per hour.</summary>
    public const string Hour = "hour";

    /// <summary>One bucket per UTC day.</summary>
    public const string Day = "day";

    /// <summary>One bucket per week, starting on Monday.</summary>
    public const string Week = "week";

    /// <summary>One bucket per month.</summary>
    public const string Month = "month";

    /// <summary>The longest period the automatic grain counts in hours.</summary>
    private static readonly TimeSpan HourLimit = TimeSpan.FromHours(36);

    /// <summary>The longest period the automatic grain counts in days.</summary>
    private static readonly TimeSpan DayLimit = TimeSpan.FromDays(36);

    /// <summary>The longest period the automatic grain counts in weeks (36 weeks).</summary>
    private static readonly TimeSpan WeekLimit = TimeSpan.FromDays(252);

    /// <summary>Every grain, in the order the help names them.</summary>
    public static IReadOnlyList<string> All { get; } = [Hour, Day, Week, Month];

    /// <summary>Reads a grain as typed: trimmed, ignoring case.</summary>
    /// <param name="text">The value of <c>--grain</c>.</param>
    /// <returns>One of <see cref="All"/>.</returns>
    /// <exception cref="CliException">
    /// The value is not a grain (<c>"&lt;x&gt;" is not a grain. Use hour, day, week or month.</c>, exit code
    /// <see cref="ExitCodes.Usage"/>); a key-like value is redacted.
    /// </exception>
    public static string Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string value = text.Trim();
        foreach (string grain in All)
        {
            if (string.Equals(value, grain, StringComparison.OrdinalIgnoreCase))
            {
                return grain;
            }
        }

        throw new CliException(
            "\"" + ApiKeyShape.RedactKeys(value) + "\" is not a grain. Use hour, day, week or month.",
            ExitCodes.Usage);
    }

    /// <summary>
    /// The grain that keeps a curve within 36 buckets: <c>hour</c> up to 36 hours, <c>day</c> up to 36 days,
    /// <c>week</c> up to 252 days (36 weeks), else <c>month</c>.
    /// </summary>
    /// <param name="length">The length of the counted period.</param>
    /// <returns>The grain.</returns>
    public static string Auto(TimeSpan length) =>
        length <= HourLimit ? Hour
        : length <= DayLimit ? Day
        : length <= WeekLimit ? Week
        : Month;

    /// <summary>The plural of a grain, for a column header such as <c>Last 36 hours</c>.</summary>
    /// <param name="grain">The grain.</param>
    /// <returns><c>hours</c>, <c>days</c>, <c>weeks</c> or <c>months</c>.</returns>
    public static string Plural(string grain)
    {
        ArgumentNullException.ThrowIfNull(grain);
        return grain switch
        {
            Hour => "hours",
            Day => "days",
            Week => "weeks",
            Month => "months",
            _ => grain + "s",
        };
    }
}
