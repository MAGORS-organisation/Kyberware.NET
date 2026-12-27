using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// The y/N question of <c>kyberware abuse quarantine</c> and <c>release</c>. The operator routes take a bare
/// link id and find the link in any workspace, so a mistyped id would withdraw, or return to service, another
/// workspace's link on a bare y. Before asking, the command therefore reads the open abuse queue and names the
/// workspace and the open reports of that link, or says that no open report names it.
/// </summary>
/// <remarks>
/// The reads only name what the question is about; they are no pre-check. A 403 on the queue ends the command,
/// because the queue and the quarantine routes share one policy; any other failure leaves the plain question.
/// </remarks>
internal static class QuarantineQuestion
{
    /// <summary>
    /// Reads what the question names and words it: the open queue (three statuses, at most
    /// <see cref="AbuseApi.MaxLimit"/> reports of each) and, when a report names the link, the workspace list.
    /// </summary>
    /// <param name="context">The context of the invocation, for the <c>--verbose</c> lines.</param>
    /// <param name="api">The API client.</param>
    /// <param name="linkId">The link id.</param>
    /// <param name="release"><see langword="true"/> for the release question.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The question.</returns>
    /// <exception cref="CliException">
    /// The key may not read the abuse queue (the instance-operator refusal of quarantining or releasing, exit code
    /// <see cref="ExitCodes.Unauthorized"/>), or the server could not be reached.
    /// </exception>
    /// <exception cref="KyberwareApiException">The server answered 401.</exception>
    public static async Task<string> BuildAsync(
        CliContext context,
        KyberwareApiClient api,
        long linkId,
        bool release,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);

        string action = release ? OperatorActions.Release : OperatorActions.Quarantine;
        ReportReader queue = new(api, AbuseApi.TriageQueue, ex => AccessDenied.InstanceOperator(action, ex));

        ReportRead read;
        try
        {
            read = await queue.ReadAsync(new ReportSelection(ReportScope.Open, null, AbuseApi.MaxLimit), cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode != 401)
        {
            WriteQueueFailure(context, ex.StatusCode);
            return Text(linkId, [], partial: false, readFailed: true, workspace: null, release);
        }
        catch (CliException ex) when (ex.Access is null && ex.InnerException is KyberwareApiException { StatusCode: 400 } refused)
        {
            WriteQueueFailure(context, refused.StatusCode);
            return Text(linkId, [], partial: false, readFailed: true, workspace: null, release);
        }

        string id = linkId.ToString(CultureInfo.InvariantCulture);
        AbuseReportDetailResponse[] matches =
            [.. read.Reports.Where(report => string.Equals(report.LinkId, id, StringComparison.Ordinal))];
        string? workspace = null;
        if (matches.Length > 0)
        {
            IReadOnlyDictionary<Guid, string>? slugs = await WorkspaceSlugs.TryReadAsync(context, api, cancellationToken);
            workspace = AbuseDisplay.Workspace(matches[0].TenantId, slugs);
        }

        return Text(linkId, matches, partial: read.FullStatuses.Count > 0, readFailed: false, workspace, release);
    }

    /// <summary>Words the question of a quarantine or a release.</summary>
    /// <param name="linkId">The link id.</param>
    /// <param name="matches">The open reports that name the link, oldest first.</param>
    /// <param name="partial">Whether the queue has more open reports than were read, so more of them may name the link.</param>
    /// <param name="readFailed">Whether the queue could not be read, or was not read at all.</param>
    /// <param name="workspace">The workspace of the oldest match (its slug or short id), when there is a match.</param>
    /// <param name="release"><see langword="true"/> for the release question.</param>
    /// <returns>
    /// With matches, the question names the workspace, the number of open reports (<c>at least</c> when
    /// <paramref name="partial"/>) and their distinct reasons; without, it says that no open report names the
    /// link, but only when the whole queue was read; otherwise the plain question.
    /// </returns>
    public static string Text(
        long linkId,
        IReadOnlyList<AbuseReportDetailResponse> matches,
        bool partial,
        bool readFailed,
        string? workspace,
        bool release)
    {
        ArgumentNullException.ThrowIfNull(matches);

        string id = linkId.ToString(CultureInfo.InvariantCulture);
        string consequence = release
            ? "It answers visitors again."
            : "It answers 410 Gone to every visitor until it is released.";

        if (matches.Count > 0)
        {
            string count = (partial ? "at least " : string.Empty)
                + (matches.Count == 1 ? "1 open report" : DisplayFormat.Count(matches.Count) + " open reports");
            string reasons = string.Join(
                ", ",
                matches.Select(report => TerminalText.Reveal(report.Reason ?? string.Empty)).Distinct(StringComparer.Ordinal));
            string named = "link " + id + " of workspace " + (workspace ?? AbuseDisplay.Workspace(matches[0].TenantId, null))
                + " (" + count + ": " + reasons + ")";
            return release
                ? "Release " + named + " from quarantine? " + consequence
                : "Quarantine " + named + "? " + consequence;
        }

        string question = release
            ? "Release link " + id + " from quarantine? " + consequence
            : "Quarantine link " + id + "? " + consequence;
        return partial || readFailed ? question : question + " No open abuse report names this link.";
    }

    /// <summary>Writes the <c>--verbose</c> line of a queue that could not be read.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="status">The HTTP status of the answer.</param>
    private static void WriteQueueFailure(CliContext context, int status)
    {
        if (context.Verbose)
        {
            context.WriteVerbose(string.Create(
                CultureInfo.InvariantCulture,
                $"Could not read the abuse queue (HTTP {status}), so the question does not name the workspace."));
        }
    }
}
