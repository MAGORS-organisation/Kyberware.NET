using System.CommandLine;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;

namespace Kyberware.Cli.Commands.Status;

/// <summary>
/// <c>kyberware status</c>: the server and the workspace the profile is signed in to, the five setup
/// steps and the health checks (part 6 spec §1.21).
/// </summary>
/// <remarks>
/// <para>
/// The command only reads (<see cref="WorkspaceReader"/>), so it sends no <c>Idempotency-Key</c>. Data
/// the key may not read, or that the server does not report, makes the item say so; a read that fails
/// makes it <c>unknown</c>. The command still exits 0 whenever the report was produced, also when items
/// need attention (<c>needs_attention</c> in the document): only a refused credential (exit 4), a server
/// that does not answer (exit 1) or another failure of <c>GET /api/v1/tenants/me</c> stop it.
/// </para>
/// <para>
/// The table shows a heading with the CLI version, the server and the workspace, then the setup and
/// health checklists in shared columns; JSON and YAML write the <see cref="StatusReport"/>; CSV one row
/// per item (<see cref="StatusColumns"/>).
/// </para>
/// </remarks>
internal static class StatusCommand
{
    /// <summary>The information line after the checklists when a required setup step is open.</summary>
    public const string SetupHint = "`kyberware setup` walks you through the open steps.";

    /// <summary>The heading of the setup checklist.</summary>
    public const string SetupHeading = "Setup";

    /// <summary>The heading of the health checklist.</summary>
    public const string HealthHeading = "Health";

    /// <summary>What the heading says when the key may not read the workspace.</summary>
    public const string WorkspaceNotVisible = "workspace " + AuthCommands.NotVisible;

    /// <summary>What the heading says when the sign-in of a token session may not read the workspace.</summary>
    public const string WorkspaceNotVisibleToSignIn = "workspace " + StatusItemWording.NotVisibleToSignIn;

    /// <summary>Sets the action of <c>kyberware status</c>.</summary>
    /// <param name="command">The <c>status</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    public static void Configure(Command command, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(services);

        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, token), cancellationToken);
        });
    }

    /// <summary>
    /// Writes the table: the heading, the setup checklist with its progress, the health checklist, and
    /// <see cref="SetupHint"/> when a required setup step is still to do or needs attention.
    /// </summary>
    /// <param name="output">The output, in the table format (the other formats write nothing here).</param>
    /// <param name="server">The server address of the profile; the heading shows its authority.</param>
    /// <param name="report">The report.</param>
    internal static void WriteTable(IOutputWriter output, Uri server, StatusReport report)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(report);

        bool tokenSession = string.Equals(report.SignIn, ProfileSettings.OidcSignIn, StringComparison.Ordinal);
        string workspace = report.Workspace is { } tenant ? "workspace " + tenant.Name
            : tokenSession ? WorkspaceNotVisibleToSignIn
            : WorkspaceNotVisible;
        output.WriteHeading("Kyberware CLI " + report.CliVersion, "· " + server.Authority + " · " + workspace);

        IReadOnlyList<ChecklistItem> setup = StatusItemView.ToChecklist(report.Setup.Steps);
        IReadOnlyList<ChecklistItem> health = StatusItemView.ToChecklist(report.Health);
        ChecklistLayout layout = ChecklistLayout.For(setup, health);
        output.WriteChecklist(SetupHeading, SetupChecklist.Progress(report.Setup.Steps), setup, layout);
        output.WriteChecklist(HealthHeading, null, health, layout);

        if (tokenSession && report.Workspace is null)
        {
            output.Info(AuthCommands.NoWorkspaceForSignIn);
        }

        if (SetupChecklist.HasOpenSteps(report.Setup.Steps))
        {
            output.Info(SetupHint);
        }
    }

    /// <summary>Reads the workspace and writes the report.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code: 0 whenever the report was produced.</returns>
    private static async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        WorkspaceSnapshot snapshot = await new WorkspaceReader(api).ReadAsync(includeHealth: true, cancellationToken);
        StatusReport report = StatusReport.Create(
            CliApplication.ProductVersion,
            ServerAddress.Format(profile.Server),
            profile.Name,
            snapshot,
            context.Now,
            context.LocalTimeZone,
            context.CredentialKind);

        switch (context.Output.Format)
        {
            case OutputFormat.Table:
                WriteTable(context.Output, profile.Server, report);
                break;
            case OutputFormat.Csv:
                context.Output.WriteList(StatusColumns.Rows(report), StatusColumns.Csv());
                break;
            default:
                context.Output.WriteObject(report);
                break;
        }

        return ExitCodes.Success;
    }
}
