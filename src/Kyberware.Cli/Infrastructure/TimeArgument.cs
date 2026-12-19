using System.Globalization;
using System.Text.RegularExpressions;

using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Reads the time options of the link commands (<c>--starts-at</c>, <c>--expires-at</c>, <c>--at</c>):
/// ISO 8601 with an offset or <c>Z</c> as given; without an offset in the local time zone of the
/// clock; a date alone at 00:00 local time.
/// </summary>
/// <remarks>
/// A local time that does not exist (the clocks jump forward) or occurs twice (the clocks go back) is
/// refused rather than guessed, with an example that adds an offset. Rule time windows follow a
/// stricter rule of their own (<c>RuleTime</c>): there a time always needs its offset.
/// </remarks>
internal static partial class TimeArgument
{
    /// <summary>The formats of the time of day, without the date.</summary>
    private static readonly string[] TimeFormats = ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"];

    /// <summary>Reads a time argument.</summary>
    /// <param name="text">The value as typed.</param>
    /// <param name="zone">The zone of a time without an offset, normally <see cref="CliContext.LocalTimeZone"/>.</param>
    /// <returns>The instant.</returns>
    /// <exception cref="CliException">
    /// The value is not an ISO 8601 date and time, or names a local time that does not exist or occurs
    /// twice in <paramref name="zone"/> (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static DateTimeOffset Parse(string text, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(zone);

        string value = text.Trim();
        Match match = Pattern().Match(value);
        if (!match.Success)
        {
            throw NotATime(value);
        }

        Group time = match.Groups["time"];
        Group offset = match.Groups["offset"];
        if (offset.Success && !time.Success)
        {
            // An offset belongs to a time of day; "2026-12-24Z" is not a valid ISO 8601 value.
            throw NotATime(value);
        }

        if (!DateTime.TryParseExact(match.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
        {
            throw NotATime(value);
        }

        DateTime local = date;
        if (time.Success)
        {
            if (!DateTime.TryParseExact(time.Value, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime clock))
            {
                throw NotATime(value);
            }

            local = date.Add(clock.TimeOfDay);
        }

        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

        if (offset.Success)
        {
            TimeSpan given = ParseOffset(offset.Value);
            try
            {
                return new DateTimeOffset(local, given);
            }
            catch (ArgumentException)
            {
                throw NotATime(value);
            }
        }

        string example = value + (time.Success ? string.Empty : "T00:00");
        if (zone.IsInvalidTime(local))
        {
            throw new CliException(
                value + " does not exist in " + zone.Id + " (the clocks change then). Add an offset, for example "
                    + example + FormatOffset(zone.BaseUtcOffset) + ".",
                ExitCodes.Usage);
        }

        if (zone.IsAmbiguousTime(local))
        {
            TimeSpan[] offsets = zone.GetAmbiguousTimeOffsets(local);
            TimeSpan suggestion = offsets.Length > 0 ? offsets[0] : zone.BaseUtcOffset;
            throw new CliException(
                value + " occurs twice in " + zone.Id + " (the clocks go back then). Add an offset, for example "
                    + example + FormatOffset(suggestion) + ".",
                ExitCodes.Usage);
        }

        try
        {
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        catch (ArgumentOutOfRangeException)
        {
            // The instant falls before year 1 or after year 9999 in UTC, for example 0001-01-01 east of
            // UTC or 9999-12-31T23:30 west of it.
            throw NotATime(value);
        }
    }

    /// <summary>Formats an offset the ISO 8601 way, for example <c>+01:00</c> or <c>-05:30</c>.</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>The text.</returns>
    internal static string FormatOffset(TimeSpan offset) =>
        (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>Reads <c>Z</c> or <c>±hh:mm</c>.</summary>
    /// <param name="text">The offset as matched.</param>
    /// <returns>The offset.</returns>
    private static TimeSpan ParseOffset(string text)
    {
        if (text is "Z" or "z")
        {
            return TimeSpan.Zero;
        }

        int hours = int.Parse(text.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture);
        int minutes = int.Parse(text.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture);
        TimeSpan offset = new(hours, minutes, 0);
        return text[0] == '-' ? -offset : offset;
    }

    /// <summary>
    /// The failure for a value that is not a date and time. The value is repeated through
    /// <see cref="ApiKeyShape.RedactKeys(string)"/>, so a key pasted by mistake is never printed.
    /// </summary>
    /// <param name="value">The value as typed, trimmed.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException NotATime(string value) =>
        new(
            "\"" + ApiKeyShape.RedactKeys(value)
                + "\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            ExitCodes.Usage);

    /// <summary>A date, an optional time of day and an optional offset.</summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(
        "^(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})(?:[Tt ](?<time>[0-9]{2}:[0-9]{2}(?::[0-9]{2}(?:\\.[0-9]{1,7})?)?))?(?<offset>[Zz]|[+-][0-9]{2}:[0-9]{2})?$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Pattern();
}
