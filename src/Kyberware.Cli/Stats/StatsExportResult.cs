namespace Kyberware.Cli.Stats;

/// <summary>
/// The document <c>kyberware stats export</c> writes in JSON and YAML after it saved a report: what was saved,
/// where, how large it is and which period and filters it covers.
/// </summary>
internal sealed record StatsExportResult
{
    /// <summary>The API name of the report: <c>timeseries</c>, <c>breakdown</c> or <c>attribution_quality</c>.</summary>
    public required string Report { get; init; }

    /// <summary>The API name of the dimension of a breakdown; left out otherwise.</summary>
    public required string? Dimension { get; init; }

    /// <summary>The grain of a time series; left out otherwise.</summary>
    public required string? Grain { get; init; }

    /// <summary>The file format: <c>csv</c> or <c>parquet</c>.</summary>
    public required string Format { get; init; }

    /// <summary>The file, as typed or the default name.</summary>
    public required string File { get; init; }

    /// <summary>The size of the file in bytes.</summary>
    public required long Bytes { get; init; }

    /// <summary>The start of the counted period, in UTC.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>The end of the counted period (exclusive), in UTC.</summary>
    public required DateTimeOffset To { get; init; }

    /// <summary><see langword="true"/> when the period is counted in whole UTC days; left out otherwise.</summary>
    public required bool? UtcDays { get; init; }

    /// <summary>The filters as sent.</summary>
    public required StatsFilters Filters { get; init; }
}
