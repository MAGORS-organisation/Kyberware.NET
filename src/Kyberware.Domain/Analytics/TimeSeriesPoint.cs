namespace Kyberware.Domain.Analytics;

/// <summary>The numbers of one interval. An interval without clicks has zeros.</summary>
/// <remarks>
/// Buckets with no traffic are still returned with zero counters, so a chart never has to
/// guess whether a gap means "no data" or "no traffic".
/// </remarks>
/// <param name="Bucket">The start of the interval, in UTC.</param>
/// <param name="Clicks">The clicks. The ones of crawlers count only with <c>include_bots=true</c>.</param>
/// <param name="Installs">The installations: the first starts of the app.</param>
/// <param name="Conversions">The conversions that the SDKs sent. With a filter for short links (<c>link_id</c>,
/// <c>campaign_id</c>), only the ones of the installations that are attributed to these short links, and only from the
/// click on.</param>
public sealed record TimeSeriesPoint(DateTimeOffset Bucket, long Clicks, long Installs, long Conversions);
