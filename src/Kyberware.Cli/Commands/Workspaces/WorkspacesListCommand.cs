using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspaces list</c>: the workspaces of the server, oldest first as the server lists them
/// (<c>GET /api/v1/tenants</c>, at most 500, no cursor); deleted ones only with <c>--all</c>. Only the
/// instance operator may list them.
/// </summary>
/// <remarks>
/// The table marks the workspace of the credential in use, read with one more request after the list
/// succeeded (<c>GET /api/v1/tenants/me</c>); a key that may not read it gets no mark. JSON, YAML and CSV
/// carry the wire list without a mark.
/// </remarks>
internal sealed class WorkspacesListCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description = "List the workspaces of the server.";

    /// <summary>The action of the operator refusal.</summary>
    internal const string OperatorAction = "list workspaces";

    /// <summary>What the refusal names first: the command a workspace owner likely wanted.</summary>
    internal const string Alternative = "`kyberware workspace show` shows your own workspace.";

    /// <summary>What the table shows when the server has no workspace.</summary>
    internal const string EmptyMessage = "There are no workspaces yet. Create one with `kyberware workspaces create <slug>`.";

    /// <summary>The warning when the list stopped at the server's cap, in every format.</summary>
    internal const string CapWarning = "The server lists at most 500 workspaces, oldest first, so newer ones may be missing.";

    /// <summary>The <c>--verbose</c> line when the workspace of the credential cannot be read.</summary>
    internal const string NoCurrentMark = "Could not read the workspace of this key, so none is marked as current.";

    /// <summary><c>--all</c>.</summary>
    private readonly Option<bool> _all = new("--all")
    {
        Description = "Include deleted workspaces.",
        Arity = ArgumentArity.Zero,
    };

    /// <summary>Builds <c>kyberware workspaces list</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        WorkspacesListCommand list = new();
        Command command = new("list", Description);
        command.Options.Add(list._all);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => list.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// The line under the table: <c>&lt;n&gt; workspaces · new one: kyberware workspaces create &lt;slug&gt; ·
    /// for scripts: --json</c> (<c>1 workspace · …</c>).
    /// </summary>
    /// <param name="count">The number of listed workspaces.</param>
    /// <returns>The line.</returns>
    internal static string Footer(int count)
    {
        string workspaces = count == 1 ? "1 workspace" : DisplayFormat.Count(count) + " workspaces";
        return workspaces + " · new one: kyberware workspaces create <slug> · for scripts: --json";
    }

    /// <summary>Lists the workspaces.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        bool includeDeleted = context.Parse.GetValue(_all);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        WorkspaceResolver resolver = new(api, ex => AccessDenied.InstanceOperator(OperatorAction, ex, Alternative));
        IReadOnlyList<TenantResponse> workspaces = await resolver.ListAsync(includeDeleted, cancellationToken);

        OutputFormat format = context.Output.Format;
        if (format == OutputFormat.Csv)
        {
            context.Output.WriteList(workspaces, WorkspaceColumns.Csv(), EmptyMessage);
        }
        else
        {
            // Only a table marks the current workspace, and only a table with rows needs the read.
            TenantResponse? own = format == OutputFormat.Table && workspaces.Count > 0
                ? await WorkspaceResolver.TryGetOwnAsync(context, api, NoCurrentMark, cancellationToken)
                : null;
            context.Output.WriteList(workspaces, WorkspaceColumns.Table(context.LocalTimeZone, own?.Id), EmptyMessage);
        }

        if (workspaces.Count >= WorkspaceApi.ListLimit)
        {
            context.Output.Warning(CapWarning);
        }

        if (format == OutputFormat.Table && workspaces.Count > 0)
        {
            context.Output.Info(Footer(workspaces.Count));
        }

        return ExitCodes.Success;
    }
}
