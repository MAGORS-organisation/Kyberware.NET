using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Analytics.Postgres;

/// <summary>
/// Export formats offered by <see cref="IAnalyticsExporter"/>.
/// </summary>
public static class AnalyticsExportFormats
{
    /// <summary>RFC 4180 comma separated values, UTF-8.</summary>
    public const string Csv = "csv";

    /// <summary>Apache Parquet, Snappy compressed by the writer's defaults.</summary>
    public const string Parquet = "parquet";

    /// <summary>Every supported format name.</summary>
    public static IReadOnlyList<string> All { get; } = [Csv, Parquet];

    /// <summary>Resolves a requested format name.</summary>
    /// <param name="value">
    /// The requested format. Case and surrounding whitespace are ignored; a blank value means <see cref="Csv"/>, the
    /// format every consumer can read.
    /// </param>
    /// <param name="format">The canonical name when the format is supported.</param>
    /// <returns><see langword="true"/> when the format is one of <see cref="All"/>.</returns>
    public static bool TryResolve(string? value, [NotNullWhen(true)] out string? format)
    {
        string requested = string.IsNullOrWhiteSpace(value) ? Csv : value.Trim().ToLowerInvariant();
        format = All.Contains(requested, StringComparer.Ordinal) ? requested : null;

        return format is not null;
    }
}
