namespace Kyberware.Cli.Links;

/// <summary>The filters of <c>GET /api/v1/links</c>, as <see cref="LinkPages"/> sends them on every page.</summary>
internal sealed record LinkQuery
{
    /// <summary>
    /// <c>search</c>: the slug or the title contains it, ignoring case. The server does not escape it,
    /// so <c>%</c> and <c>_</c> act as wildcards.
    /// </summary>
    public string? Search { get; init; }

    /// <summary><c>tags</c>: a link must carry every one of them. Empty for no filter.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary><c>domain_id</c>: only the links of one domain.</summary>
    public Guid? DomainId { get; init; }

    /// <summary><c>campaign_id</c>: only the links created from one template.</summary>
    public Guid? CampaignId { get; init; }

    /// <summary><c>is_active</c>: only switched-on (<see langword="true"/>) or switched-off links.</summary>
    public bool? IsActive { get; init; }

    /// <summary>
    /// <c>include_quarantined=true</c>: also the links quarantined after an abuse report. Archived links
    /// are listed anyway unless <see cref="IsActive"/> is <see langword="true"/>.
    /// </summary>
    public bool IncludeQuarantined { get; init; }
}
