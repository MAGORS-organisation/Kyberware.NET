using System.Globalization;
using System.Text.RegularExpressions;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Analytics;

/// <summary>
/// The period a statistic counts: from <see cref="From"/> (included) to <see cref="To"/> (excluded).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Parse"/> reads <c>--from</c>, <c>--to</c> and <c>--last</c>: the end defaults to now, the
/// length to 30 days, and the server's cap of 731 days is checked here. A time without an offset is a
/// time in the local zone; a date alone starts at 00:00 local time, and as <c>--to</c> it includes
/// that whole day, so the period ends at 00:00 local time of the next day.
/// </para>
/// <para>
/// Both ends are sent as UTC <c>yyyy-MM-ddTHH:mm:ssZ</c> (<see cref="Wire"/>): the server reads a time
/// without an offset in its own zone, and a <c>+</c> in a query is a space. The event stream gets
/// <c>from</c> only, because a <c>to</c> would freeze its window.
/// </para>
/// </remarks>
/// <param name="From">The start, included.</param>
/// <param name="To">The end, excluded.</param>
internal sealed partial record TimeWindow(DateTimeOffset From, DateTimeOffset To)
{
    /// <summary>The longest period the server counts, in days.</summary>
    public const int MaxDays = 731;

    /// <summary>The length of a period when neither <c>--from</c> nor <c>--last</c> is given.</summary>
    public static readonly TimeSpan DefaultLength = TimeSpan.FromDays(30);

    /// <summary>The shortest <c>--last</c>.</summary>
    private static readonly TimeSpan MinimumLength = TimeSpan.FromMinutes(1);

    /// <summary>The longest period, <see cref="MaxDays"/> days.</summary>
    private static readonly TimeSpan MaximumLength = TimeSpan.FromDays(MaxDays);

    /// <summary>The length of the period.</summary>
    public TimeSpan Length => To - From;

    /// <summary>The period of the same length right before this one: from <c>From − Length</c> to <see cref="From"/>.</summary>
    public TimeWindow Previous => new(From - Length, From);

    /// <summary>Reads the period of <c>--from</c>, <c>--to</c> and <c>--last</c>.</summary>
    /// <param name="from">The value of <c>--from</c>, or <see langword="null"/>.</param>
    /// <param name="to">The value of <c>--to</c>, or <see langword="null"/>.</param>
    /// <param name="last">The value of <c>--last</c>, or <see langword="null"/>.</param>
    /// <param name="now">The current instant, the default end.</param>
    /// <param name="zone">The zone of times without an offset and of dates, normally <see cref="CliContext.LocalTimeZone"/>.</param>
    /// <returns>The period.</returns>
    /// <exception cref="CliException">
    /// <c>--last</c> and <c>--from</c> are both given (<c>Use either --last or --from, not both.</c>), a time
    /// or duration cannot be read (the texts of <see cref="TimeArgument"/> and <see cref="DurationArgument"/>),
    /// the period starts at or after its end (<c>The period must start before it ends.</c>), or it is longer
    /// than 731 days (<c>A period may cover at most 731 days.</c>); exit code <see cref="ExitCodes.Usage"/>.
    /// </exception>
    public static TimeWindow Parse(string? from, string? to, string? last, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        if (last is not null && from is not null)
        {
            throw new CliException("Use either --last or --from, not both.", ExitCodes.Usage);
        }

        DateTimeOffset? start = from is null ? null : TimeArgument.Parse(from, zone);
        DateTimeOffset end = to is null ? now : ParseEnd(to, zone);
        TimeSpan length = last is null
            ? DefaultLength
            : DurationArgument.Parse(last, "--last", MinimumLength, MaximumLength);

        DateTimeOffset begin = start ?? StartBefore(end, length);
        if (begin >= end)
        {
            throw new CliException("The period must start before it ends.", ExitCodes.Usage);
        }

        if (end - begin > MaximumLength)
        {
            throw new CliException("A period may cover at most 731 days.", ExitCodes.Usage);
        }

        return new TimeWindow(begin, end);
    }

    /// <summary>An instant as the API takes it: UTC to the second, <c>yyyy-MM-ddTHH:mm:ssZ</c>.</summary>
    /// <param name="instant">The instant; a fraction of a second is left out.</param>
    /// <returns>For example <c>2026-11-05T17:42:13Z</c>.</returns>
    public static string Wire(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    /// <remarks>Written by hand: the generated text would print <see cref="Previous"/>, whose own text prints its previous period, without end.</remarks>
    public override string ToString() =>
        "TimeWindow { From = " + From.ToString("O", CultureInfo.InvariantCulture)
            + ", To = " + To.ToString("O", CultureInfo.InvariantCulture) + " }";

    /// <summary>
    /// Reads the end of a period: a date alone is 00:00 local time of the next day, so the period
    /// includes that whole day; anything else is read by <see cref="TimeArgument.Parse"/>.
    /// </summary>
    /// <param name="text">The value of <c>--to</c>.</param>
    /// <param name="zone">The local zone.</param>
    /// <returns>The end, excluded.</returns>
    /// <exception cref="CliException">The value is not a time (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static DateTimeOffset ParseEnd(string text, TimeZoneInfo zone)
    {
        string value = text.Trim();
        if (!DateOnlyPattern().IsMatch(value)
            || !DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
        {
            return TimeArgument.Parse(value, zone);
        }

        if (date == DateTime.MaxValue.Date)
        {
            throw NotATime(value);
        }

        try
        {
            return StartOfDay(DateTime.SpecifyKind(date.AddDays(1), DateTimeKind.Unspecified), zone);
        }
        catch (ArgumentOutOfRangeException)
        {
            // The next midnight falls after year 9999 in UTC.
            throw NotATime(value);
        }
    }

    /// <summary>
    /// The instant a local calendar day starts: its midnight, or, where the clocks jump over midnight,
    /// the first local time after the jump; where midnight occurs twice, the first of the two.
    /// </summary>
    /// <param name="midnight">The local midnight of the day.</param>
    /// <param name="zone">The local zone.</param>
    /// <returns>The instant.</returns>
    private static DateTimeOffset StartOfDay(DateTime midnight, TimeZoneInfo zone)
    {
        if (zone.IsInvalidTime(midnight))
        {
            // The clocks jump forward over midnight: the day starts at the jump, which the offset of the
            // time just before it reaches from midnight.
            TimeSpan before = zone.GetUtcOffset(midnight.AddTicks(-1));
            return new DateTimeOffset(midnight, before).ToOffset(zone.GetUtcOffset(new DateTimeOffset(midnight, before)));
        }

        if (zone.IsAmbiguousTime(midnight))
        {
            // The clocks go back over midnight: the day starts at the first midnight, the one with the
            // larger offset.
            TimeSpan first = zone.GetAmbiguousTimeOffsets(midnight).Max();
            return new DateTimeOffset(midnight, first);
        }

        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
    }

    /// <summary>The start of a period of a length that ends at an instant; the earliest instant when it would be earlier.</summary>
    /// <param name="end">The end.</param>
    /// <param name="length">The length.</param>
    /// <returns>The start, in the offset of the end where that can be written.</returns>
    private static DateTimeOffset StartBefore(DateTimeOffset end, TimeSpan length)
    {
        DateTime utcEnd = end.UtcDateTime;
        if (utcEnd - DateTime.MinValue < length)
        {
            return DateTimeOffset.MinValue;
        }

        try
        {
            return end - length;
        }
        catch (ArgumentOutOfRangeException)
        {
            // In the first day of year 1 a negative offset cannot be written; the instant is the same in UTC.
            return new DateTimeOffset(utcEnd - length, TimeSpan.Zero);
        }
    }

    /// <summary>
    /// The failure for a date whose end of day cannot be represented, worded as
    /// <see cref="TimeArgument.Parse"/> words a value that is not a date and time.
    /// </summary>
    /// <param name="value">The value as typed, trimmed.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException NotATime(string value) =>
        new(
            "\"" + ApiKeyShape.RedactKeys(value)
                + "\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            ExitCodes.Usage);

    /// <summary>A date alone, <c>yyyy-MM-dd</c>.</summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex DateOnlyPattern();
}
