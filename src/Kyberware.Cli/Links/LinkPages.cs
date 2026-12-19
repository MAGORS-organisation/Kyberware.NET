using System.Globalization;
using System.Runtime.CompilerServices;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>
/// Reads <c>GET /api/v1/links</c> page by page: every page resends every filter with the cursor of the
/// previous one, until the server sends no cursor or an empty page.
/// </summary>
/// <remarks>
/// A long listing can meet the read rate limit (600 requests a minute), so every page is requested
/// with <c>retryOnRateLimit: true</c>: a 429 with a short <c>Retry-After</c> is waited out and the same
/// page requested again.
/// </remarks>
internal static class LinkPages
{
    /// <summary>Reads the pages of a query.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="query">The filters, sent on every page.</param>
    /// <param name="pageSize">
    /// The <c>limit</c> of the next page, asked before every request, so a caller can shrink the last
    /// page to what it still needs; clamped to 1..<see cref="LinkApi.MaxPageSize"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <returns>The pages in order; stop enumerating to stop reading.</returns>
    public static async IAsyncEnumerable<LinkPage> ReadAsync(
        KyberwareApiClient api,
        LinkQuery query,
        Func<int> pageSize,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(pageSize);

        string? cursor = null;
        while (true)
        {
            int limit = Math.Clamp(pageSize(), 1, LinkApi.MaxPageSize);
            PagedResponse<LinkResponse> page = await api.GetAsync<PagedResponse<LinkResponse>>(
                LinkApi.Links,
                BuildQuery(query, limit, cursor),
                cancellationToken,
                retryOnRateLimit: true);

            yield return new LinkPage(page.Items, page.NextCursor);

            if (string.IsNullOrEmpty(page.NextCursor) || page.Items.Count == 0)
            {
                yield break;
            }

            cursor = page.NextCursor;
        }
    }

    /// <summary>
    /// The query parameters of one page, in the order <c>search</c>, <c>tags</c>, <c>domainId</c>,
    /// <c>campaignId</c>, <c>isActive</c>, <c>includeArchived</c>, <c>limit</c>, <c>cursor</c>; absent
    /// filters are left out.
    /// </summary>
    /// <param name="query">The filters.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="cursor">The cursor of the page, or <see langword="null"/> for the first.</param>
    /// <returns>The parameters, in sending order.</returns>
    internal static Dictionary<string, string?> BuildQuery(LinkQuery query, int limit, string? cursor)
    {
        ArgumentNullException.ThrowIfNull(query);

        string? tags = query.Tags.Count == 0 ? null : string.Join(',', query.Tags);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["search"] = string.IsNullOrEmpty(query.Search) ? null : query.Search,
            ["tags"] = tags,
            ["domainId"] = query.DomainId?.ToString("D", CultureInfo.InvariantCulture),
            ["campaignId"] = query.CampaignId?.ToString("D", CultureInfo.InvariantCulture),
            ["isActive"] = query.IsActive switch
            {
                true => "true",
                false => "false",
                null => null,
            },
            ["includeArchived"] = query.IncludeQuarantined ? "true" : null,
            ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            ["cursor"] = cursor,
        };
    }
}
