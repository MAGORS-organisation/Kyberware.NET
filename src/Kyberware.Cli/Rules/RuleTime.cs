using System.Globalization;
using System.Text.RegularExpressions;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Reads the instant of a rule time window (<c>time_window.from</c> and <c>to</c>, and
/// <c>links rules add --from/--to</c>), so that one text means one instant in the YAML and on the
/// command line.
/// </summary>
/// <remarks>
/// A date and time must carry its UTC offset (<c>Z</c> or <c>+01:00</c>); a date alone means 00:00
/// UTC. A local time without an offset is refused instead of being read in some zone, because the
/// server evaluates every window in UTC.
/// </remarks>
internal static partial class RuleTime
{
    /// <summary>What a time window value has to look like, as one sentence for messages.</summary>
    public const string OffsetRequired =
        "Write the time with its UTC offset, for example 2026-12-24T18:00:00Z. A date alone means 00:00 UTC.";

    /// <summary>The longest text that can be a timestamp; longer texts are refused without matching.</summary>
    private const int MaxLength = 64;

    /// <summary>The digits of a second's fraction that one tick resolves (100 ns).</summary>
    private const int FractionDigits = 7;

    /// <summary>The largest UTC offset in minutes (14 hours).</summary>
    private const int MaxOffsetMinutes = 14 * 60;

    /// <summary>Reads a time window instant.</summary>
    /// <param name="text">
    /// An ISO 8601 date (<c>2026-12-24</c>, read as 00:00 UTC) or a date and time with an offset
    /// (<c>2026-12-24T18:00:00Z</c>, <c>2026-12-24T19:00+01:00</c>); surrounding white space is ignored.
    /// </param>
    /// <param name="value">The instant, with the offset as written (UTC for a date alone).</param>
    /// <returns><see langword="true"/> when the text is such a date or timestamp.</returns>
    public static bool TryParse(string text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        if (trimmed.Length > MaxLength)
        {
            return false;
        }

        Match match = TimestampPattern().Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        int year = Number(match, "year");
        int month = Number(match, "month");
        int day = Number(match, "day");
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        if (!match.Groups["hour"].Success)
        {
            return TryCreate(year, month, day, 0, 0, 0, 0, TimeSpan.Zero, out value);
        }

        int hour = Number(match, "hour");
        int minute = Number(match, "minute");
        int second = match.Groups["second"].Success ? Number(match, "second") : 0;
        if (hour > 23 || minute > 59 || second > 59)
        {
            return false;
        }

        long ticks = 0;
        if (match.Groups["fraction"].Success)
        {
            string fraction = match.Groups["fraction"].Value.PadRight(FractionDigits, '0');
            ticks = long.Parse(fraction, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        TimeSpan offset = TimeSpan.Zero;
        if (match.Groups["sign"].Success)
        {
            int offsetHours = Number(match, "offsetHours");
            int offsetMinutes = match.Groups["offsetMinutes"].Success ? Number(match, "offsetMinutes") : 0;
            int total = (offsetHours * 60) + offsetMinutes;
            if (offsetMinutes > 59 || total > MaxOffsetMinutes)
            {
                return false;
            }

            offset = TimeSpan.FromMinutes(match.Groups["sign"].Value == "-" ? -total : total);
        }

        return TryCreate(year, month, day, hour, minute, second, ticks, offset, out value);
    }

    /// <summary>Builds the instant, refusing values outside the range of <see cref="DateTimeOffset"/>.</summary>
    /// <param name="year">The year.</param>
    /// <param name="month">The month.</param>
    /// <param name="day">The day.</param>
    /// <param name="hour">The hour.</param>
    /// <param name="minute">The minute.</param>
    /// <param name="second">The second.</param>
    /// <param name="ticks">The fraction of the second in ticks.</param>
    /// <param name="offset">The UTC offset.</param>
    /// <param name="value">The instant.</param>
    /// <returns><see langword="true"/> when the instant exists.</returns>
    private static bool TryCreate(
        int year, int month, int day, int hour, int minute, int second, long ticks, TimeSpan offset, out DateTimeOffset value)
    {
        try
        {
            value = new DateTimeOffset(year, month, day, hour, minute, second, offset).AddTicks(ticks);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Year 1 with a positive offset or year 9999 with a negative one leaves the UTC range.
            value = default;
            return false;
        }
    }

    /// <summary>Reads a matched group of ASCII digits.</summary>
    /// <param name="match">The match.</param>
    /// <param name="group">The group name.</param>
    /// <returns>The number.</returns>
    private static int Number(Match match, string group) =>
        int.Parse(match.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>yyyy-MM-dd</c>, optionally followed by <c>T</c> (or a space), <c>HH:mm</c>, optional
    /// <c>:ss</c> and fraction, and a required offset <c>Z</c>, <c>±HH</c>, <c>±HHmm</c> or <c>±HH:mm</c>.
    /// </summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(
        "^(?<year>[0-9]{4})-(?<month>[0-9]{2})-(?<day>[0-9]{2})"
        + "(?:[Tt ](?<hour>[0-9]{2}):(?<minute>[0-9]{2})(?::(?<second>[0-9]{2})(?:\\.(?<fraction>[0-9]{1,7}))?)?"
        + "(?:[Zz]|(?<sign>[+-])(?<offsetHours>[0-9]{2})(?::?(?<offsetMinutes>[0-9]{2}))?))?$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex TimestampPattern();
}
