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

    /// <summary>The most amounts of one key in a breakdown. All real currencies together are fewer.</summary>
    public const int MaxAmountsPerKey = 200;

    /// <summary>
    /// The most amounts of one breakdown, and the most rows that a store reads for it. It is not less than
    /// <see cref="MaxExportRows"/>, so each key of the report has a row.
    /// </summary>
    public const int MaxBreakdownAmounts = 100_000;
}
