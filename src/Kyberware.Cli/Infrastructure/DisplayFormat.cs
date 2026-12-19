using System.Globalization;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// How times and numbers appear: tables show the local time of the clock's zone to the minute
/// (<c>yyyy-MM-dd HH:mm</c>); CSV keeps the instant in ISO 8601 round-trip form, so scripts lose
/// nothing; JSON and YAML print the wire values as they are. Counts, percentages and sizes take the
/// English invariant forms <c>1,204</c>, <c>12.4%</c> and <c>12.4 MB</c>, whatever the culture.
/// </summary>
internal static class DisplayFormat
{
    /// <summary>The format of a time in a table.</summary>
    public const string TimestampFormat = "yyyy-MM-dd HH:mm";

    /// <summary>The units of <see cref="Bytes(long)"/> from 1000 bytes on, each 1000 times the one before.</summary>
    private static readonly string[] SizeUnits = ["kB", "MB", "GB", "TB", "PB", "EB"];

    /// <summary>Formats an instant for a table, in a time zone.</summary>
    /// <param name="value">The instant.</param>
    /// <param name="zone">The zone to show it in, normally <see cref="CliContext.LocalTimeZone"/>.</param>
    /// <returns>For example <c>2026-12-24 18:00</c>.</returns>
    public static string Timestamp(DateTimeOffset value, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return TimeZoneInfo.ConvertTime(value, zone).ToString(TimestampFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>Formats an instant for a table, in a time zone; an absent instant stays absent.</summary>
    /// <param name="value">The instant, or <see langword="null"/>.</param>
    /// <param name="zone">The zone to show it in.</param>
    /// <returns>The text, or <see langword="null"/> when <paramref name="value"/> is.</returns>
    public static string? Timestamp(DateTimeOffset? value, TimeZoneInfo zone) =>
        value is DateTimeOffset instant ? Timestamp(instant, zone) : null;

    /// <summary>Formats an instant for CSV: ISO 8601 round-trip form with its offset.</summary>
    /// <param name="value">The instant.</param>
    /// <returns>For example <c>2026-12-24T17:00:00.0000000+00:00</c>.</returns>
    public static string Iso(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Formats a count with a comma between the thousands.</summary>
    /// <param name="value">The count.</param>
    /// <returns>For example <c>1,204</c>.</returns>
    public static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Formats a fraction as a percentage with one decimal, rounded half away from zero, without a space.</summary>
    /// <param name="ratio">The fraction, for example <c>0.124</c>.</param>
    /// <returns>For example <c>12.4%</c>, and <c>100.0%</c> for 1.</returns>
    public static string Percent(decimal ratio)
    {
        decimal percent = decimal.Round(ratio * 100m, 1, MidpointRounding.AwayFromZero);
        if (percent == 0m)
        {
            // A small negative fraction rounds to a negative zero, which would read -0.0%.
            percent = 0m;
        }

        return percent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    /// Formats a size: below 1000 in bytes, otherwise with one decimal in the largest unit (powers of
    /// 1000: <c>kB</c>, <c>MB</c>, <c>GB</c> and on) that keeps the rounded number below 1000.
    /// </summary>
    /// <param name="bytes">The size in bytes.</param>
    /// <returns>For example <c>532 bytes</c>, <c>1 byte</c>, <c>1.4 kB</c>, <c>12.4 MB</c> or <c>3.1 GB</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    public static string Bytes(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);

        if (bytes < 1000)
        {
            return bytes == 1 ? "1 byte" : bytes.ToString(CultureInfo.InvariantCulture) + " bytes";
        }

        decimal divisor = 1000m;
        int unit = 0;
        decimal value = decimal.Round(bytes / divisor, 1, MidpointRounding.AwayFromZero);
        while (value >= 1000m && unit < SizeUnits.Length - 1)
        {
            divisor *= 1000m;
            unit++;
            value = decimal.Round(bytes / divisor, 1, MidpointRounding.AwayFromZero);
        }

        return value.ToString("0.0", CultureInfo.InvariantCulture) + " " + SizeUnits[unit];
    }
}
