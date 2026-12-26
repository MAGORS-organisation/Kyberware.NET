using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Analytics;

/// <summary>The period and the filters of a report.</summary>
/// <param name="From">Start of the period. Default: 30 days before the end.</param>
/// <param name="To">End of the period, which is not in it. Default: now.</param>
/// <param name="LinkId">Only this short link.</param>
/// <param name="CampaignId">Only the short links of this campaign.</param>
/// <param name="Country">Only the clicks from this country, a code of two letters.</param>
/// <param name="Platform">Only this platform: <c>ios</c>, <c>android</c>, <c>desktop</c>, <c>other</c>, <c>bot</c> or <c>unknown</c>.</param>
/// <param name="IncludeBots">Whether the clicks of crawlers count too. Default: <c>false</c>.</param>
public readonly record struct ReportQuery(
    [FromQuery(Name = "from")] DateTimeOffset? From,
    [FromQuery(Name = "to")] DateTimeOffset? To,
    [FromQuery(Name = "link_id")] string? LinkId,
    [FromQuery(Name = "campaign_id")] Guid? CampaignId,
    [FromQuery(Name = "country")] string? Country,
    [FromQuery(Name = "platform")] string? Platform,
    [FromQuery(Name = "include_bots")] bool? IncludeBots);
