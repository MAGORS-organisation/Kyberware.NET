namespace Kyberware.Domain.Analytics;

/// <summary>The totals of a period.</summary>
/// <remarks>
/// <see cref="Attributed"/> is reported separately from <see cref="Installs"/> on purpose: the
/// difference between the two is the share of installs the engine could not tie back to a click,
/// and hiding it would be exactly the kind of laundering the product refuses to do.
/// </remarks>
/// <param name="Clicks">The clicks. The ones of crawlers count only with <c>include_bots=true</c>.</param>
/// <param name="Installs">The installations: the first starts of the app.</param>
/// <param name="Attributed">The installations with a match. They are a part of <c>installs</c>.</param>
/// <param name="Conversions">The conversions that the SDKs sent. With a filter for short links (<c>link_id</c>,
/// <c>campaign_id</c>), only the ones of the installations that are attributed to these short links, and only from the
/// click on.</param>
/// <param name="ConversionRate">The conversions divided by the clicks, with four decimal places. Zero without
/// clicks.</param>
public sealed record FunnelSummary(
    long Clicks,
    long Installs,
    long Attributed,
    long Conversions,
    decimal ConversionRate);
