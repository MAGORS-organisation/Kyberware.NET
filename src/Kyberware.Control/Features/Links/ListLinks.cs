using System.Text.Json;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Links;

/// <summary>
/// <c>GET /api/v1/links</c> and <c>GET /api/v1/links/{id}</c> — search, tag filter and paging.
/// </summary>
/// <remarks>
/// Paging is by cursor rather than by page number. A link list is ordered newest first and is
/// written to constantly, so an offset page skips and repeats rows as the table shifts underneath
/// it, and the cost of <c>OFFSET n</c> grows with <c>n</c>. The cursor names the last row seen.
/// </remarks>
public static class ListLinks
{
    /// <summary>Lists the tenant's links.</summary>
    /// <param name="search">Text that the slug or the title must have. The case does not matter.</param>
    /// <param name="tags">Tags with a comma between them. A short link must have all of them.</param>
    /// <param name="domainId">Only the short links of this domain.</param>
    /// <param name="campaignId">Only the short links of this campaign.</param>
    /// <param name="isActive">Only the short links that are switched on, or only those that are switched off.</param>
    /// <param name="includeQuarantined">Whether quarantined short links are in the list too.</param>
    /// <param name="page">Which page.</param>
    /// <param name="links">Link storage.</param>
    /// <param name="domains">Domain storage, for the hosts of the page.</param>
    /// <param name="presenter">Builds the short URL and the QR URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page and the cursor for the next one.</returns>
    public static async Task<IResult> HandleAsync(
        [FromQuery(Name = "search")] string? search,
        [FromQuery(Name = "tags")] string? tags,
        [FromQuery(Name = "domain_id")] Guid? domainId,
        [FromQuery(Name = "campaign_id")] Guid? campaignId,
        [FromQuery(Name = "is_active")] bool? isActive,
        [FromQuery(Name = "include_quarantined")] bool? includeQuarantined,
        [AsParameters] PageQuery page,
        LinkRepository links,
        DomainRepository domains,
        LinkPresentation presenter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(presenter);

        LinkListQuery query = new()
        {
            Search = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            Tags = ParseTags(tags),
            DomainId = domainId,
            CampaignId = campaignId,
            IsActive = isActive,
            IncludeQuarantined = includeQuarantined ?? false,
        };

        PagedResponse<Link> rows = await links.ListAsync(query, page.Request, cancellationToken);

        // One read for all hosts on the page rather than one per row.
        Dictionary<Guid, string> hosts = await domains.GetHostsAsync(
            [.. rows.Items.Select(link => link.DomainId).Distinct()],
            cancellationToken);

        return TypedResults.Ok(rows.Map(link =>
            presenter.Project(link, hosts.GetValueOrDefault(link.DomainId, string.Empty))));
    }

    /// <summary>Reads one link.</summary>
    /// <param name="id">The link identifier, as text because identifiers are 64 bit.</param>
    /// <param name="links">Link storage.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="presenter">Builds the short URL and the QR URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the link, or 404.</returns>
    /// <remarks>
    /// A link belonging to another tenant is not in the queryable at all, so it arrives here as an
    /// ordinary miss and leaves as 404 — never 403, which would confirm the identifier exists.
    /// </remarks>
    public static async Task<IResult> GetAsync(
        string id,
        LinkRepository links,
        DomainRepository domains,
        LinkPresentation presenter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(presenter);

        if (!LinkRoute.TryParseId(id, out long linkId))
        {
            return KyberwareProblem.NotFound("There is no link with that identifier.");
        }

        Link? link = await links.GetAsync(linkId, includeQuarantined: true, cancellationToken);

        if (link is null)
        {
            return KyberwareProblem.NotFound("There is no link with that identifier.");
        }

        LinkDomain? domain = await domains.GetAsync(link.DomainId, cancellationToken);

        return TypedResults.Ok(presenter.Project(link, domain?.Host ?? string.Empty));
    }

    /// <summary>Reads the revisions of a link, newest first.</summary>
    /// <param name="id">The link identifier.</param>
    /// <param name="page">Which page.</param>
    /// <param name="links">Link storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The revisions, or 404 when there is no such link.</returns>
    /// <remarks>
    /// The stored snapshot is returned as it was written rather than re-projected into the current
    /// response shape. A history that silently changes shape when the API does is not a history, and
    /// the question after an incident is what this link was serving at that moment — including the
    /// fields the current version no longer has.
    /// </remarks>
    public static async Task<IResult> GetVersionsAsync(
        string id,
        [AsParameters] PageQuery page,
        LinkRepository links,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);

        if (!LinkRoute.TryParseId(id, out long linkId))
        {
            return KyberwareProblem.NotFound("There is no link with that identifier.");
        }

        Link? link = await links.GetAsync(linkId, includeQuarantined: true, cancellationToken);

        if (link is null)
        {
            return KyberwareProblem.NotFound("There is no link with that identifier.");
        }

        PagedResponse<LinkVersion> revisions =
            await links.GetRevisionsAsync(linkId, page.Request, cancellationToken);

        return TypedResults.Ok(revisions.Map(static revision => new LinkVersionSummary
        {
            Version = revision.Version,
            ChangedBy = revision.ChangedBy,
            ChangedAt = revision.ChangedAt,
            ChangeNote = revision.ChangeNote,
            Snapshot = ParseSnapshot(revision.Snapshot),
        }));
    }

    /// <summary>
    /// Reads a stored revision document so that it can be embedded rather than escaped.
    /// </summary>
    /// <param name="snapshot">The stored document.</param>
    /// <returns>The document as a JSON value, or an empty object when it will not parse.</returns>
    /// <remarks>
    /// The element is cloned because the parsed document is disposed on the way out of this method,
    /// and an element that outlives its document reads freed memory.
    /// </remarks>
    private static JsonElement ParseSnapshot(string snapshot)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(snapshot);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            using JsonDocument empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }

    /// <summary>Splits the comma separated tag filter.</summary>
    /// <param name="tags">The query value.</param>
    /// <returns>The tags, or <see langword="null"/> when none were supplied.</returns>
    private static List<string>? ParseTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
        {
            return null;
        }

        string[] parts = tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length == 0)
        {
            return null;
        }

        List<string> normalized = new(parts.Length);

        foreach (string part in parts)
        {
            normalized.Add(part.ToLowerInvariant());
        }

        return normalized;
    }
}
