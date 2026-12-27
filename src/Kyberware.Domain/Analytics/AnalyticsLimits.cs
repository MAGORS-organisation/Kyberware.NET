namespace Kyberware.Domain.Analytics;

/// <summary>The sizes of the analytics reports.</summary>
/// <remarks>
/// Constants and not settings: a client must know them, and the OpenAPI document publishes them.
/// </remarks>
public static class AnalyticsLimits
{
    /// <summary>The rows of a breakdown when the request has no <c>limit</c>.</summary>
    public const int DefaultBreakdownRows = 500;

    /// <summary>The most rows of a breakdown.</summary>
    public const int MaxBreakdownRows = 5_000;

    /// <summary>The most rows of a breakdown in a file, and their number when the request has no <c>limit</c>.</summary>
    public const int MaxExportRows = 100_000;
}
