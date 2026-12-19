namespace Kyberware.Cli.Analytics;

/// <summary>The control-plane paths of the statistics: every one a <c>GET</c> that needs the <c>analytics:read</c> scope.</summary>
internal static class AnalyticsApi
{
    /// <summary>Clicks, installs and conversions per bucket of a period, with their totals (<c>TimeSeriesResponse</c>).</summary>
    public const string Clicks = "/api/v1/analytics/clicks";

    /// <summary>The same time series as <see cref="Clicks"/>, by the installs' route of the API.</summary>
    public const string Installs = "/api/v1/analytics/installs";

    /// <summary>Clicks, installs and conversion values per value of one dimension (<c>BreakdownResponse</c>).</summary>
    public const string Breakdown = "/api/v1/analytics/breakdown";

    /// <summary>Clicks, installs, attributed installs and conversions of a period (<c>FunnelSummary</c>).</summary>
    public const string Funnels = "/api/v1/analytics/funnels";

    /// <summary>How the installs of a period were matched (<c>AttributionQualityResponse</c>).</summary>
    public const string AttributionQuality = "/api/v1/analytics/attribution-quality";

    /// <summary>A report of a period as a CSV or Parquet file.</summary>
    public const string Export = "/api/v1/analytics/export";

    /// <summary>
    /// Server-Sent Events with a snapshot of the funnel whenever it changes. Without <c>to</c> the window
    /// keeps its length and moves with the server's clock; a <c>to</c> freezes it.
    /// </summary>
    public const string Stream = "/api/v1/analytics/stream";
}
