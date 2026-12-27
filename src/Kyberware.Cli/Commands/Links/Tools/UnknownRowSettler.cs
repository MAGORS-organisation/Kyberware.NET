using Kyberware.Cli.Http;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// After an import stopped, looks up the rows whose result is unknown and that name their own slug: a
/// link with that slug on that domain, created no earlier than the batch was answered (less a margin),
/// was created by the import. Rows with generated slugs cannot be settled this way. For the rows that stay
/// unknown in an export, <see cref="FirebaseImport.SkipExistingAsync"/> does it again when the import is resumed.
/// </summary>
/// <remarks>
/// The margin keeps a slug that existed before the import from counting as created by it, while the
/// server's <c>Date</c> header, written once the first results are flushed, may come after the first
/// rows were created.
/// </remarks>
internal static class UnknownRowSettler
{
    /// <summary>How long before the batch's answer a link may have been created and still count.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(60);

    /// <summary>The detail of a row found on the server.</summary>
    public const string FoundDetail = "Found on the server after the import stopped.";

    /// <summary>Looks the unknown rows up and marks the ones found as created.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="rows">The rows of the import.</param>
    /// <param name="now">The current instant, for rows without a time of their batch.</param>
    /// <param name="cancellationToken">Cancels the lookups.</param>
    /// <returns>A task that completes when every row was looked at, or at the first failed lookup.</returns>
    /// <remarks>
    /// A failed lookup ends the settling quietly: the rows stay unknown, which is what they are, and the
    /// failure that stopped the import is the one to report.
    /// </remarks>
    public static async Task SettleAsync(KyberwareApiClient api, IReadOnlyList<ImportRow> rows, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(rows);

        foreach (ImportRow row in rows.Where(row => row.Status == ImportRowResult.Unknown))
        {
            LinkResponse? found;
            try
            {
                found = await FindAsync(api, row, cancellationToken);
            }
            catch (KyberwareApiException)
            {
                return;
            }
            catch (CliException)
            {
                return;
            }

            if (found is not null && found.CreatedAt >= (row.SentAt ?? now) - Margin)
            {
                row.MarkCreated(found.Id, found.ShortUrl, FoundDetail);
            }
        }
    }

    /// <summary>Finds the link that has the slug of a row on the domain of the row.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="row">The row, with its domain.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The link, or <see langword="null"/> when there is none or the row names no slug of its own.</returns>
    /// <remarks>
    /// Each row is a request of its own, so many rows meet the rate limit as the pages of a long list do. Thus the first
    /// page waits as long as a later one: a resumed import that stops here writes no report, and would stop here again.
    /// </remarks>
    public static async Task<LinkResponse?> FindAsync(KyberwareApiClient api, ImportRow row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(row);

        if (row.CustomSlug is not { } custom || row.DomainId is not Guid domainId || !SlugPolicy.TryNormalize(custom, out string slug))
        {
            return null;
        }

        LinkQuery query = new() { Search = slug, DomainId = domainId };
        int pages = 0;
        await foreach (PagedResponse<LinkResponse> page in LinkPages.ReadAsync(
            api, query, () => LinkApi.MaxPageSize, cancellationToken, firstWait: WriteRetryPolicy.MaxPageRetryAfter))
        {
            LinkResponse? match = page.Items.FirstOrDefault(link => string.Equals(link.Slug, slug, StringComparison.Ordinal));
            if (match is not null || ++pages >= LinkResolver.MaxPages)
            {
                return match;
            }
        }

        return null;
    }
}
