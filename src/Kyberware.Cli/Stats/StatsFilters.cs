using Kyberware.Cli.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The filters of a statistics document as they were sent: <c>{"link_id"?, "campaign_id"?, "country"?,
/// "platform"?, "include_bots"}</c>. The labels of the link and the template are not part of it; scripts get
/// the stable ids.
/// </summary>
internal sealed record StatsFilters
{
    /// <summary>The link of <c>--link</c>, a decimal id, or <see langword="null"/>.</summary>
    public required string? LinkId { get; init; }

    /// <summary>The template of <c>--template</c>, or <see langword="null"/>.</summary>
    public required Guid? CampaignId { get; init; }

    /// <summary>The ISO 3166 alpha-2 code of <c>--country</c>, or <see langword="null"/>.</summary>
    public required string? Country { get; init; }

    /// <summary>The platform of <c>--platform</c>, or <see langword="null"/>.</summary>
    public required string? Platform { get; init; }

    /// <summary>Whether crawler and bot clicks count.</summary>
    public required bool IncludeBots { get; init; }

    /// <summary>The filters of a query.</summary>
    /// <param name="filter">The filters after the lookups.</param>
    /// <returns>The document part.</returns>
    public static StatsFilters From(AnalyticsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return new StatsFilters
        {
            LinkId = filter.LinkId,
            CampaignId = filter.CampaignId,
            Country = filter.Country,
            Platform = filter.Platform,
            IncludeBots = filter.IncludeBots,
        };
    }
}
