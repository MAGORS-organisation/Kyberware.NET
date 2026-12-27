using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// Looks up the links of the reported rows for the table of <c>kyberware abuse reports</c>, so a workspace sees
/// its links by short URL (and which are quarantined) rather than by id. The lookups only improve the table:
/// a failed one leaves that row with the link id. JSON, YAML and CSV carry the link id and make no lookup.
/// </summary>
internal static class ReportLinks
{
    /// <summary>The most links one listing looks up, one request each.</summary>
    public const int MaxLookups = 20;

    /// <summary>The information line when more links were reported than looked up.</summary>
    internal const string CappedNotice = "Only the first 20 links were looked up, so the other rows show link ids.";

    /// <summary>The information line when a lookup failed.</summary>
    internal const string FailedNotice = "Some links could not be read, so those rows show link ids.";

    /// <summary>
    /// Reads <c>GET /api/v1/links/{id}</c> for the distinct link ids of the reports in display order, at most
    /// <see cref="MaxLookups"/>, one after the other (a 429 is waited out). An answer outside 2xx other than 401
    /// leaves that link out and writes a <c>--verbose</c> line; a 401 and a server that cannot be reached end
    /// the command.
    /// </summary>
    /// <param name="context">The context of the invocation, for the <c>--verbose</c> lines.</param>
    /// <param name="api">The API client.</param>
    /// <param name="reports">The reports in display order.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The links read, and whether the cap was reached or a lookup failed.</returns>
    /// <exception cref="KyberwareApiException">The server answered 401.</exception>
    /// <exception cref="CliException">The server could not be reached.</exception>
    public static async Task<ReportLinkRead> ReadAsync(
        CliContext context,
        KyberwareApiClient api,
        IReadOnlyList<AbuseReportDetailResponse> reports,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(reports);

        // One more than is looked up says that the cap was reached. The listing can have 50,000 reports.
        List<string> ids =
        [
            .. reports
                .Select(report => report.LinkId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .Take(MaxLookups + 1),
        ];

        Dictionary<string, LinkResponse> links = new(StringComparer.Ordinal);
        bool failed = false;
        foreach (string id in ids.Take(MaxLookups))
        {
            try
            {
                links[id] = await api.GetAsync<LinkResponse>(LinkApi.Link(id), null, cancellationToken, retryOnRateLimit: true);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode != 401)
            {
                failed = true;
                if (context.Verbose)
                {
                    context.WriteVerbose(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Could not read link {id} (HTTP {ex.StatusCode})."));
                }
            }
        }

        return new ReportLinkRead(links, ids.Count > MaxLookups, failed);
    }

    /// <summary>The information lines after the table, each when it applies, in this order: the cap, then a failed lookup.</summary>
    /// <param name="read">What <see cref="ReadAsync"/> read.</param>
    /// <returns>The lines; none when every link was read.</returns>
    public static IReadOnlyList<string> Notices(ReportLinkRead read)
    {
        ArgumentNullException.ThrowIfNull(read);

        List<string> notices = [];
        if (read.Capped)
        {
            notices.Add(CappedNotice);
        }

        if (read.Failed)
        {
            notices.Add(FailedNotice);
        }

        return notices;
    }
}
