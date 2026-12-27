namespace Kyberware.Domain.Analytics;

/// <summary>
/// One bucket of a time series report. Buckets are aligned in UTC according to the
/// <c>grain</c> query parameter and are returned in ascending order.
/// </summary>
/// <remarks>
/// Buckets with no traffic are still returned with zero counters, so a chart never has to
/// guess whether a gap means "no data" or "no traffic".
/// </remarks>
/// <param name="Bucket">Inclusive start of the bucket in UTC.</param>
/// <param name="Clicks">Number of human clicks in the bucket. Crawler traffic is excluded unless
/// the <c>include_bots=true</c> query parameter is passed.</param>
/// <param name="Installs">Number of first application opens attributed to the bucket.</param>
/// <param name="Conversions">Number of conversion events reported by the SDK in the bucket. With <c>link_id</c> or
/// <c>campaign_id</c>, only the ones of the installations that are attributed to these short links, and only from the click
/// on.</param>
public sealed record TimeSeriesPoint(DateTimeOffset Bucket, long Clicks, long Installs, long Conversions);
