using System.ComponentModel;

using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Analytics;

/// <summary>The period and the filters of a report.</summary>
/// <param name="From">Start of the period.</param>
/// <param name="To">End of the period.</param>
/// <param name="LinkId">Only this short link.</param>
/// <param name="CampaignId">Only the short links of this campaign.</param>
/// <param name="Country">Only this country.</param>
/// <param name="Platform">Only this platform.</param>
/// <param name="IncludeBots">Whether the clicks of crawlers count too.</param>
/// <remarks>The OpenAPI document does not read the comments of these members, so each has a <c>[Description]</c>.</remarks>
public readonly record struct ReportQuery(
    [FromQuery(Name = "from")]
    [Description("Start of the period, at most 731 days before the end. Default: 30 days before the end.")]
    DateTimeOffset? From,
    [FromQuery(Name = "to")]
    [Description("End of the period. The period does not include this instant. Default: now.")]
    DateTimeOffset? To,
    [FromQuery(Name = "link_id")]
    [Description("Only this short link.")]
    string? LinkId,
    [FromQuery(Name = "campaign_id")]
    [Description("Only the short links that this campaign has now.")]
    Guid? CampaignId,
    [FromQuery(Name = "country")]
    [Description("Only the clicks from this country, a code of two letters, for example `SK`.")]
    string? Country,
    [FromQuery(Name = "platform")]
    [Description("Only this platform: `ios`, `android`, `desktop`, `other`, `bot` or `unknown`.")]
    string? Platform,
    [FromQuery(Name = "include_bots")]
    [Description("Whether the clicks of crawlers count too. Default: `false`.")]
    bool? IncludeBots);
