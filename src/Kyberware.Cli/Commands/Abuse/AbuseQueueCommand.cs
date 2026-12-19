using System.CommandLine;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// <c>kyberware abuse queue</c>: the abuse reports of every workspace on the server
/// (<c>GET /api/v1/admin/abuse-reports</c>), read status by status, oldest first; the instance operator only.
/// The command makes no pre-check: only the server knows who the operator is, so a 403 is worded as the
/// operator refusal, with <c>kyberware abuse reports</c> as the alternative.
/// </summary>
/// <remarks>
/// The table names each workspace by its slug from one read of the workspace list, or by its short id when that
/// read fails; JSON, YAML and CSV make no lookup and carry the workspace id.
/// </remarks>
internal sealed class AbuseQueueCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "List the abuse reports of every workspace on the server. Instance operator only.";

    /// <summary>What the table shows when no open report is listed.</summary>
    internal const string NoOpenReports = "The abuse queue has no open reports.";

    /// <summary>What the table shows when no report of any status is listed.</summary>
    internal const string NoReports = "There are no abuse reports on this server.";

    /// <summary>The options of the list.</summary>
    private readonly ReportListOptions _options = new();

    /// <summary>Creates the command's options.</summary>
    private AbuseQueueCommand()
    {
    }

    /// <summary>Builds <c>kyberware abuse queue</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AbuseQueueCommand queue = new();
        Command command = new("queue", Description);
        queue._options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => queue.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// The line under the table: <c>&lt;n&gt; reports · decide: kyberware abuse decide &lt;ID of the first row&gt;
    /// --decision &lt;decision&gt; --note &lt;text&gt; · full texts: --output yaml · for scripts: --json</c>.
    /// </summary>
    /// <param name="reports">The listed reports; at least one.</param>
    /// <returns>The line.</returns>
    internal static string Footer(IReadOnlyList<AbuseReportDetailResponse> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);

        return AbuseDisplay.ReportCount(reports.Count) + " · decide: kyberware abuse decide " + ShortId.Of(reports[0].Id)
            + " --decision <decision> --note <text> · full texts: --output yaml · for scripts: --json";
    }

    /// <summary>The sentence of an empty table.</summary>
    /// <param name="selection">The statuses that were read.</param>
    /// <returns>The sentence.</returns>
    internal static string EmptyMessage(ReportSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);

        return selection.Scope switch
        {
            ReportScope.One => "The abuse queue has no " + selection.Status + " reports.",
            ReportScope.All => NoReports,
            _ => NoOpenReports,
        };
    }

    /// <summary>Lists the queue.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ReportSelection selection = _options.Read(context.Parse);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        ReportReader reader = new(
            api,
            AbuseApi.TriageQueue,
            ex => AccessDenied.InstanceOperator(OperatorActions.ReadQueue, ex, OperatorActions.QueueAlternative));
        ReportRead read = await reader.ReadAsync(selection, cancellationToken);
        IReadOnlyList<AbuseReportDetailResponse> reports = read.Reports;

        if (context.Output.Format == OutputFormat.Table)
        {
            IReadOnlyDictionary<Guid, string>? slugs = reports.Count > 0
                ? await WorkspaceSlugs.TryReadAsync(context, api, cancellationToken)
                : null;
            context.Output.WriteList(reports, ReportColumns.QueueTable(context.LocalTimeZone, slugs), EmptyMessage(selection));
            if (reports.Count > 0)
            {
                context.Output.Info(Footer(reports));
            }
        }
        else
        {
            context.Output.WriteList(reports, ReportColumns.QueueCsv, EmptyMessage(selection));
        }

        foreach (string warning in AbuseDisplay.TruncationWarnings(read))
        {
            context.Output.Warning(warning);
        }

        return ExitCodes.Success;
    }
}
