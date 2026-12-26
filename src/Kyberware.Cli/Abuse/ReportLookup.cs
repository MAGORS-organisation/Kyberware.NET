using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// Finds the report a short form names in the abuse queue: the ids that end with its hex digits
/// (<see cref="ShortId.Match{T}"/>), first among the open reports, then, only when none matched, among the
/// closed ones. The oldest <see cref="AbuseApi.MaxLimit"/> reports of each status are read, so a newer report of a
/// status with more reports cannot be found by its short form; its whole id works without a lookup.
/// </summary>
internal static class ReportLookup
{
    /// <summary>The hint when no listed report matched and every status was read completely.</summary>
    internal const string NotFoundHint = "`kyberware abuse queue --all` lists the reports; add --json to see their whole ids.";

    /// <summary>The hint when several reports matched.</summary>
    internal const string SeveralHint = "Name the report by its whole id.";

    /// <summary>The scopes the lookup reads, in order: the open reports first, the closed ones only when needed.</summary>
    private static readonly ReportScope[] Scopes = [ReportScope.Open, ReportScope.Closed];

    /// <summary>Finds the one report whose id ends with a short form.</summary>
    /// <param name="queue">The reader of the abuse queue, built with the refusal of the command.</param>
    /// <param name="shortForm">The short form, trimmed: hex digits and hyphens, so it is echoed as it is.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The report.</returns>
    /// <exception cref="CliException">
    /// Several reports match (exit code <see cref="ExitCodes.Usage"/>, the whole ids listed), none matches (exit
    /// code <see cref="ExitCodes.NotFound"/>; when a status has more reports, the message says that only a part of the
    /// reports was searched), or a read failed as <see cref="ReportReader.ReadAsync"/> describes.
    /// </exception>
    public static async Task<AbuseReportDetailResponse> FindAsync(
        ReportReader queue,
        string shortForm,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentException.ThrowIfNullOrWhiteSpace(shortForm);

        List<string> full = [];
        foreach (ReportScope scope in Scopes)
        {
            ReportRead read = await queue.ReadAsync(new ReportSelection(scope, null, AbuseApi.MaxLimit), cancellationToken);
            full.AddRange(read.FullStatuses);

            IReadOnlyList<AbuseReportDetailResponse> matches = ShortId.Match(read.Reports, report => report.Id, shortForm);
            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count > 1)
            {
                throw new CliException(
                    "Several abuse reports have ids that end with " + shortForm + ": "
                        + string.Join(", ", matches.Select(report => report.Id.ToString("D", CultureInfo.InvariantCulture))) + ".",
                    ExitCodes.Usage,
                    SeveralHint);
            }
        }

        if (full.Count == 0)
        {
            throw new CliException("No abuse report has an id that ends with " + shortForm + ".", ExitCodes.NotFound, NotFoundHint);
        }

        List<string> statuses = [.. ReportStatus.All.Where(status => full.Contains(status, StringComparer.Ordinal))];
        throw new CliException(
            "None of the abuse reports that the CLI reads has an id that ends with " + shortForm + ".",
            ExitCodes.NotFound,
            "Name the report by its whole id: the CLI reads only the oldest " + DisplayFormat.Count(AbuseApi.MaxLimit)
                + " reports of each status, and there are more " + AbuseDisplay.JoinWithAnd(statuses) + " reports.");
    }
}
