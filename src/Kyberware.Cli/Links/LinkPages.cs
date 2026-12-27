using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>
/// Reads <c>GET /api/v1/links</c> page by page (<see cref="KyberwareApiClient.GetPagesAsync{T}"/>), for the callers that
/// stop at a link they look for, or that filter the links themselves.
/// </summary>
/// <remarks>
/// A long listing can meet the read rate limit (600 requests a minute), so a 429 is waited out: a later page for up to
/// one minute, and the first page for up to 30 seconds if the caller names no other time.
/// </remarks>
internal static class LinkPages
{
    /// <summary>Reads the pages of a query.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="query">The filters, sent on every page.</param>
    /// <param name="wanted">
    /// How many more links the caller wants, asked before every request; a page holds at most <see cref="LinkApi.MaxPageSize"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <param name="firstWait">The longest wait for the first page; <see cref="WriteRetryPolicy.MaxRetryAfter"/> when absent.</param>
    /// <returns>The pages in order; stop enumerating to stop reading.</returns>
    public static IAsyncEnumerable<PagedResponse<LinkResponse>> ReadAsync(
        KyberwareApiClient api,
        LinkQuery query,
        Func<int> wanted,
        CancellationToken cancellationToken,
        TimeSpan? firstWait = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(wanted);

        return api.GetPagesAsync<LinkResponse>(
            LinkApi.Links, BuildQuery(query), wanted, cancellationToken, firstWait ?? WriteRetryPolicy.MaxRetryAfter);
    }

    /// <summary>
    /// The filters of a query, in the order <c>search</c>, <c>tags</c>, <c>domain_id</c>, <c>campaign_id</c>,
    /// <c>is_active</c>, <c>include_quarantined</c>; absent filters are left out of the request.
    /// </summary>
    /// <param name="query">The filters.</param>
    /// <returns>The parameters, in sending order; <see langword="null"/> for an absent filter.</returns>
    internal static Dictionary<string, string?> BuildQuery(LinkQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["search"] = string.IsNullOrEmpty(query.Search) ? null : query.Search,
            ["tags"] = query.Tags.Count == 0 ? null : string.Join(',', query.Tags),
            [LinkApi.DomainId] = query.DomainId?.ToString("D", CultureInfo.InvariantCulture),
            ["campaign_id"] = query.CampaignId?.ToString("D", CultureInfo.InvariantCulture),
            ["is_active"] = query.IsActive switch
            {
                true => "true",
                false => "false",
                null => null,
            },
            [LinkApi.IncludeQuarantined] = query.IncludeQuarantined ? "true" : null,
        };
    }
}
