using System.CommandLine;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// <c>kyberware abuse reports</c>: the abuse reports filed against the links of the workspace
/// (<c>GET /api/v1/abuse-reports</c>), read status by status, oldest first. Without options it lists the open
/// reports, so it shows at least every new report <c>kyberware status</c> counts.
/// </summary>
/// <remarks>
/// The table names each link by its short URL, looked up for at most <see cref="ReportLinks.MaxLookups"/> links;
/// JSON, YAML and CSV make no lookup and carry the link id.
/// </remarks>
internal sealed class AbuseReportsCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "List the abuse reports filed against the links of the workspace.";

    /// <summary>What the table shows when no open report is listed.</summary>
    internal const string NoOpenReports = "There are no open abuse reports against the links of this workspace.";

    /// <summary>What the table shows when no report of any status is listed.</summary>
    internal const string NoReports = "There are no abuse reports against the links of this workspace.";

    /// <summary>The options of the list.</summary>
    private readonly ReportListOptions _options = new();

    /// <summary>Creates the command's options.</summary>
    private AbuseReportsCommand()
    {
    }

    /// <summary>Builds <c>kyberware abuse reports</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AbuseReportsCommand reports = new();
        Command command = new("reports", Description);
        reports._options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => reports.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>The line under the table: <c>&lt;n&gt; reports · full texts: --output yaml · for scripts: --json</c>.</summary>
    /// <param name="count">The number of listed reports; at least one.</param>
    /// <returns>The line.</returns>
    internal static string Footer(int count) =>
        AbuseDisplay.ReportCount(count) + " · full texts: --output yaml · for scripts: --json";

    /// <summary>The sentence of an empty table.</summary>
    /// <param name="selection">The statuses that were read.</param>
    /// <returns>The sentence.</returns>
    internal static string EmptyMessage(ReportSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);

        return selection.Scope switch
        {
            ReportScope.One => "There are no " + selection.Status + " abuse reports against the links of this workspace.",
            ReportScope.All => NoReports,
            _ => NoOpenReports,
        };
    }

    /// <summary>Lists the reports.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ReportSelection selection = _options.Read(context.Parse);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        ReportRead read = await new ReportReader(api, AbuseApi.TenantReports, AccessDenied.ReadAbuseReports)
            .ReadAsync(selection, cancellationToken);
        IReadOnlyList<AbuseReportDetailResponse> reports = read.Reports;

        OutputFormat format = context.Output.Format;
        if (format == OutputFormat.Table)
        {
            ReportLinkRead links = reports.Count > 0
                ? await ReportLinks.ReadAsync(context, api, reports, cancellationToken)
                : new ReportLinkRead(new Dictionary<string, LinkResponse>(StringComparer.Ordinal), Capped: false, Failed: false);
            context.Output.WriteList(reports, ReportColumns.Table(context.LocalTimeZone, links.Links), EmptyMessage(selection));
            if (reports.Count > 0)
            {
                foreach (string notice in ReportLinks.Notices(links))
                {
                    context.Output.Info(notice);
                }

                context.Output.Info(Footer(reports.Count));
            }
        }
        else
        {
            context.Output.WriteList(reports, ReportColumns.Csv, EmptyMessage(selection));
        }

        foreach (string warning in AbuseDisplay.TruncationWarnings(read))
        {
            context.Output.Warning(warning);
        }

        return ExitCodes.Success;
    }
}
