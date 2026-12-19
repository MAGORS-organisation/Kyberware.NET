using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// Reads one of the report lists (<see cref="AbuseApi.TenantReports"/> or <see cref="AbuseApi.TriageQueue"/>)
/// status by status: the server lists the oldest reports first, at most <see cref="AbuseApi.MaxLimit"/> per
/// request and without a cursor, so an unfiltered list would hide the newest open reports behind old closed ones.
/// </summary>
internal sealed class ReportReader
{
    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>The list to read.</summary>
    private readonly string _path;

    /// <summary>Builds the refusal of the command for a 403.</summary>
    private readonly Func<Exception?, CliException> _forbidden;

    /// <summary>Creates a reader of one list.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="path"><see cref="AbuseApi.TenantReports"/> or <see cref="AbuseApi.TriageQueue"/>.</param>
    /// <param name="forbidden">The refusal of the command for a 403, for example <c>AccessDenied.ReadAbuseReports</c>.</param>
    public ReportReader(KyberwareApiClient api, string path, Func<Exception?, CliException> forbidden)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(forbidden);

        _api = api;
        _path = path;
        _forbidden = forbidden;
    }

    /// <summary>
    /// Reads the statuses of a selection in order, one <c>GET &lt;path&gt;?status=&lt;s&gt;&amp;limit=&lt;n&gt;</c>
    /// each (a 429 is waited out), and merges the answers: each report once (the first one read wins, as a
    /// report can change status between two requests), oldest first, then by id.
    /// </summary>
    /// <param name="selection">The statuses and the cap per status.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The reports and the statuses whose answer was full.</returns>
    /// <exception cref="CliException">
    /// The key may not read the list (the refusal given to the constructor, exit code
    /// <see cref="ExitCodes.Unauthorized"/>), or the server refused the query (exit code
    /// <see cref="ExitCodes.InvalidData"/>, with its detail), or it could not be reached.
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other answer outside 2xx.</exception>
    public async Task<ReportRead> ReadAsync(ReportSelection selection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);

        string limit = selection.Limit.ToString(CultureInfo.InvariantCulture);
        List<AbuseReportDetailResponse> reports = [];
        HashSet<Guid> seen = [];
        List<string> full = [];
        foreach (string status in selection.Statuses)
        {
            Dictionary<string, string?> query = new(StringComparer.Ordinal)
            {
                [AbuseApi.Status] = status,
                [AbuseApi.Limit] = limit,
            };

            PagedResponse<AbuseReportDetailResponse> page;
            try
            {
                page = await _api.GetAsync<PagedResponse<AbuseReportDetailResponse>>(
                    _path,
                    query,
                    cancellationToken,
                    retryOnRateLimit: true);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 403)
            {
                throw _forbidden(ex);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 400)
            {
                throw ProblemTranslator.WithInformativeDetail(ex);
            }

            IReadOnlyList<AbuseReportDetailResponse> items = page.Items ?? [];
            if (items.Count >= selection.Limit)
            {
                full.Add(status);
            }

            foreach (AbuseReportDetailResponse report in items)
            {
                if (report is not null && seen.Add(report.Id))
                {
                    reports.Add(report);
                }
            }
        }

        AbuseReportDetailResponse[] ordered =
        [
            .. reports
                .OrderBy(report => report.CreatedAt)
                .ThenBy(report => report.Id.ToString("D", CultureInfo.InvariantCulture), StringComparer.Ordinal),
        ];
        return new ReportRead(ordered, full, selection.Limit);
    }
}
