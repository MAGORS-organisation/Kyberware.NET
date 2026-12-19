using System.Globalization;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>
/// The names of <c>kyberware stats export</c>: the reports as the API takes them, the file format, and the file
/// name a report is saved under when <c>-o</c> is not given.
/// </summary>
internal static class StatsExportNames
{
    /// <summary>The time series report: clicks, installs and conversions per bucket.</summary>
    public const string TimeSeries = "timeseries";

    /// <summary>The breakdown report: one row per value of a dimension.</summary>
    public const string Breakdown = "breakdown";

    /// <summary>The attribution quality report: installs per match type.</summary>
    public const string Quality = "attribution_quality";

    /// <summary>The CSV format.</summary>
    public const string Csv = "csv";

    /// <summary>The Parquet format.</summary>
    public const string Parquet = "parquet";

    /// <summary>The extension of a CSV file.</summary>
    private const string CsvExtension = ".csv";

    /// <summary>The extension of a Parquet file.</summary>
    private const string ParquetExtension = ".parquet";

    /// <summary>The format of a date in a file name.</summary>
    private const string DateFormat = "yyyyMMdd";

    /// <summary>
    /// Reads <c>--report</c>: trimmed, ignoring case, <c>-</c> as <c>_</c>; <c>quality</c> and
    /// <c>attribution_quality</c> both name the attribution quality. Without it, the breakdown when
    /// <c>--dimension</c> is given, else the time series.
    /// </summary>
    /// <param name="text">The value of <c>--report</c>, or <see langword="null"/>.</param>
    /// <param name="dimensionGiven">Whether <c>--dimension</c> was given.</param>
    /// <returns><see cref="TimeSeries"/>, <see cref="Breakdown"/> or <see cref="Quality"/>.</returns>
    /// <exception cref="CliException">
    /// The value is not a report (<c>"&lt;x&gt;" is not a report. Use timeseries, breakdown or quality.</c>, exit
    /// code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static string ParseReport(string? text, bool dimensionGiven)
    {
        if (text is null)
        {
            return dimensionGiven ? Breakdown : TimeSeries;
        }

        string typed = text.Trim();
        string value = typed.ToLowerInvariant().Replace('-', '_');
        return value switch
        {
            TimeSeries => TimeSeries,
            Breakdown => Breakdown,
            "quality" or Quality => Quality,
            _ => throw new CliException(
                "\"" + ApiKeyShape.RedactKeys(typed) + "\" is not a report. Use timeseries, breakdown or quality.",
                ExitCodes.Usage),
        };
    }

    /// <summary>
    /// The file format: <c>--format</c> (csv or parquet, ignoring case), else the extension of the file name
    /// (<c>.csv</c> or <c>.parquet</c>, ignoring case), else CSV. Other extensions are not checked.
    /// </summary>
    /// <param name="format">The value of <c>--format</c>, or <see langword="null"/>.</param>
    /// <param name="file">The value of <c>-o</c>, or <see langword="null"/>; <c>-</c> has no extension.</param>
    /// <returns><see cref="Csv"/> or <see cref="Parquet"/>.</returns>
    /// <exception cref="CliException">
    /// The format is not csv or parquet, or the file name ends in the other one (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static string ResolveFormat(string? format, string? file)
    {
        string extension = file is null || string.Equals(file, LocalFiles.StandardStream, StringComparison.Ordinal)
            ? string.Empty
            : Path.GetExtension(file.Trim());
        string? fromName = string.Equals(extension, CsvExtension, StringComparison.OrdinalIgnoreCase) ? Csv
            : string.Equals(extension, ParquetExtension, StringComparison.OrdinalIgnoreCase) ? Parquet
            : null;

        if (format is null)
        {
            return fromName ?? Csv;
        }

        string chosen = format.Trim().ToLowerInvariant();
        if (chosen is not (Csv or Parquet))
        {
            throw new CliException("--format must be csv or parquet.", ExitCodes.Usage);
        }

        if (fromName is not null && !string.Equals(fromName, chosen, StringComparison.Ordinal))
        {
            throw new CliException("The file name ends in " + extension + ", but --format is " + chosen + ".", ExitCodes.Usage);
        }

        return chosen;
    }

    /// <summary>
    /// The file name of a report saved without <c>-o</c>:
    /// <c>kyberware-&lt;part&gt;-&lt;first&gt;-&lt;last&gt;.&lt;csv|parquet&gt;</c>, with <c>&lt;part&gt;</c>
    /// <c>timeseries-&lt;grain&gt;</c>, <c>breakdown-&lt;dimension&gt;</c> or <c>attribution-quality</c>, and the first
    /// and last day of the counted period as <c>yyyyMMdd</c>: in UTC when it is counted in whole UTC days, else in
    /// the local zone. The server's suggested name (UTC dates, exclusive end, no dimension) is not used.
    /// </summary>
    /// <param name="report">The report (<see cref="TimeSeries"/>, <see cref="Breakdown"/> or <see cref="Quality"/>).</param>
    /// <param name="grain">The grain of a time series, or <see langword="null"/>.</param>
    /// <param name="dimension">The dimension of a breakdown, or <see langword="null"/>.</param>
    /// <param name="plan">The counting plan.</param>
    /// <param name="zone">The local time zone.</param>
    /// <param name="format">The file format.</param>
    /// <returns>The file name, relative to the current directory.</returns>
    public static string Default(string report, string? grain, StatsDimension? dimension, StatsPlan plan, TimeZoneInfo zone, string format)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(format);

        string part = report switch
        {
            TimeSeries => "timeseries-" + (grain ?? StatsGrain.Day),
            Breakdown => "breakdown-" + (dimension?.Name ?? StatsDimension.Channel.Name),
            _ => "attribution-quality",
        };
        string first = DateOf(plan.Counted.From, plan.UtcDays, zone);
        string last = DateOf(plan.Counted.To.AddSeconds(-1), plan.UtcDays, zone);
        return "kyberware-" + part + "-" + first + "-" + last + "." + format;
    }

    /// <summary>The day of an instant for a file name.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="utc">Whether the day is the UTC day.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The day as <c>yyyyMMdd</c>.</returns>
    private static string DateOf(DateTimeOffset instant, bool utc, TimeZoneInfo zone) =>
        (utc ? instant.UtcDateTime : TimeZoneInfo.ConvertTime(instant, zone).DateTime).ToString(DateFormat, CultureInfo.InvariantCulture);
}
