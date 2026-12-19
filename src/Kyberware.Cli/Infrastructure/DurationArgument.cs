using System.Globalization;
using System.Text.RegularExpressions;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Reads the duration options, such as <c>--timeout</c> of <c>domains verify</c> and <c>--expires-in</c>
/// of <c>keys create</c>: a whole number from 1 to 999999 followed by <c>s</c>, <c>m</c>, <c>h</c> or
/// <c>d</c> (seconds, minutes, hours, days; either case), for example <c>90d</c>, <c>12h</c> or
/// <c>30m</c>.
/// </summary>
internal static partial class DurationArgument
{
    /// <summary>The largest number a duration may hold.</summary>
    private const int MaxCount = 999_999;

    /// <summary>Reads a duration option and checks it against the option's range.</summary>
    /// <param name="text">The value as typed.</param>
    /// <param name="optionName">The option, for example <c>--timeout</c>, as the messages name it.</param>
    /// <param name="minimum">The shortest duration the option accepts.</param>
    /// <param name="maximum">The longest duration the option accepts.</param>
    /// <param name="examples">
    /// The examples the message for a value that is not a duration names, inside the option's range:
    /// <c>90d, 12h or 30m</c> unless the option asks for others, such as <c>5s or 30s</c>.
    /// </param>
    /// <returns>The duration.</returns>
    /// <exception cref="CliException">
    /// The value is not a duration (<c>--timeout needs a duration such as 90d, 12h or 30m.</c>), or it is
    /// outside the range (<c>--timeout must be between 1 minute and 24 hours.</c>); exit code
    /// <see cref="ExitCodes.Usage"/>.
    /// </exception>
    public static TimeSpan Parse(
        string text,
        string optionName,
        TimeSpan minimum,
        TimeSpan maximum,
        string examples = "90d, 12h or 30m")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(optionName);
        ArgumentException.ThrowIfNullOrWhiteSpace(examples);
        if (minimum > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(minimum), minimum, "The shortest duration is longer than the longest.");
        }

        Match match = Pattern().Match(text.Trim());
        int count;
        if (!match.Success
            || !int.TryParse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out count)
            || count is < 1 or > MaxCount)
        {
            throw new CliException(optionName + " needs a duration such as " + examples + ".", ExitCodes.Usage);
        }

        TimeSpan unit = char.ToLowerInvariant(match.Groups["unit"].Value[0]) switch
        {
            's' => TimeSpan.FromSeconds(1),
            'm' => TimeSpan.FromMinutes(1),
            'h' => TimeSpan.FromHours(1),
            _ => TimeSpan.FromDays(1),
        };

        TimeSpan value = TimeSpan.FromTicks(unit.Ticks * count);
        if (value < minimum || value > maximum)
        {
            throw new CliException(
                optionName + " must be between " + Format(minimum) + " and " + Format(maximum) + ".",
                ExitCodes.Usage);
        }

        return value;
    }

    /// <summary>
    /// A duration in words, in the largest unit it is a whole number of: <c>30 seconds</c>,
    /// <c>10 minutes</c>, <c>1 hour</c>, <c>90 days</c>. Days are used from two days on, so a day is
    /// <c>24 hours</c>; a remainder below a second is rounded up to a whole second.
    /// </summary>
    /// <param name="value">The duration; a negative one counts as zero.</param>
    /// <returns>The duration in words.</returns>
    public static string Format(TimeSpan value)
    {
        long seconds = (long)Math.Ceiling(Math.Max(value.TotalSeconds, 0));
        const long Minute = 60;
        const long Hour = 60 * Minute;
        const long Day = 24 * Hour;

        if (seconds >= 2 * Day && seconds % Day == 0)
        {
            return Count(seconds / Day, "day");
        }

        if (seconds >= Hour && seconds % Hour == 0)
        {
            return Count(seconds / Hour, "hour");
        }

        if (seconds >= Minute && seconds % Minute == 0)
        {
            return Count(seconds / Minute, "minute");
        }

        return Count(seconds, "second");
    }

    /// <summary>A count and its unit, singular for one.</summary>
    /// <param name="count">The count.</param>
    /// <param name="unit">The unit in the singular.</param>
    /// <returns>For example <c>1 hour</c> or <c>24 hours</c>.</returns>
    private static string Count(long count, string unit) =>
        count == 1
            ? "1 " + unit
            : string.Create(CultureInfo.InvariantCulture, $"{count} {unit}s");

    /// <summary>A duration: up to six digits and a unit letter.</summary>
    /// <returns>The pattern, with the groups <c>count</c> and <c>unit</c>.</returns>
    [GeneratedRegex(@"^(?<count>[0-9]{1,6})(?<unit>[smhdSMHD])\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
