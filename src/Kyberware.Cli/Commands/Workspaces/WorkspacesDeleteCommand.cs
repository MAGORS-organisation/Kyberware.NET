using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspaces delete &lt;workspace&gt;</c>: deletes a workspace for good
/// (<c>DELETE /api/v1/tenants/{id}</c>). Its keys, sign-ins and links stop working, its data stays on the server
/// for the audit trail, and its slug is never used again. Only the instance operator may delete workspaces.
/// </summary>
/// <remarks>
/// A deletion cannot be undone, so in a terminal the user types the slug to confirm; <c>--yes</c> skips the
/// question, and without a terminal <c>--yes</c> is required. The caller's own workspace is never deleted
/// (<see cref="WorkspaceGuard"/>, before the question and also with <c>--yes</c>). A workspace that is already
/// deleted is reported as such without a request.
/// </remarks>
internal sealed class WorkspacesDeleteCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description =
        "Delete a workspace for good: it stops working and its data stays for the audit trail. Asks you to type its slug unless --yes"
        + " is given.";

    /// <summary>The action of the operator refusal.</summary>
    internal const string OperatorAction = "delete workspaces";

    /// <summary>What deleting a workspace means, in the question.</summary>
    internal const string Consequences =
        "(its keys, sign-ins and links stop working, its data stays on the server for the audit trail, and its slug is never used again;"
        + " this cannot be undone)";

    /// <summary>The <c>&lt;workspace&gt;</c> argument.</summary>
    private readonly Argument<string?> _workspace = WorkspaceArgument.Create();

    /// <summary>Builds <c>kyberware workspaces delete</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        WorkspacesDeleteCommand delete = new();
        Command command = new("delete", Description);
        command.Arguments.Add(delete._workspace);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => delete.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Deletes the workspace after the checks and the confirmation.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = WorkspaceInputs.ParseReference(context.Parse.GetValue(_workspace) ?? string.Empty);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        WorkspaceResolver resolver = new(api, ex => AccessDenied.InstanceOperator(OperatorAction, ex));
        TenantResponse workspace = await resolver.ResolveAsync(reference, cancellationToken);
        string slug = WorkspaceDisplay.Slug(workspace);

        if (WorkspaceStatus.IsDeleted(workspace))
        {
            WriteResult(context, workspace, deleted: true);
            context.Output.Info("Workspace " + slug + " is already deleted.");
            return ExitCodes.Success;
        }

        await WorkspaceGuard.CheckAsync(context, api, resolver, workspace, "delete", cancellationToken);

        string expected = workspace.Slug is { } typed && Confirmation.IsTypeable(typed)
            ? typed
            : workspace.Id.ToString("D", CultureInfo.InvariantCulture);
        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            "delete workspace " + slug + " for good " + Consequences,
            expected,
            "Deleting workspace " + slug,
            "delete",
            cancellationToken);
        if (!confirmed)
        {
            WriteResult(context, workspace, deleted: false);
            context.Output.Info("Workspace " + slug + " was kept.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(HttpMethod.Delete, WorkspaceApi.Tenant(workspace.Id), IdempotencyKeys.New(), cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.InstanceOperator(OperatorAction, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw WorkspaceProblems.Gone(slug, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 409 && ex.Problem?.Type == ProblemCodes.WriteConflict)
        {
            throw WorkspaceProblems.OperatorProtected(slug, "delete", ex);
        }

        WriteResult(context, workspace, deleted: true);
        context.Output.Success("Workspace " + slug + " deleted.");
        context.Output.Info("Its data stays on the server for the audit trail, and the slug " + slug + " cannot be used again.");
        return ExitCodes.Success;
    }

    /// <summary>Writes the <see cref="WorkspaceDeleteResult"/> in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="workspace">The workspace.</param>
    /// <param name="deleted">Whether the workspace is deleted after the command.</param>
    private static void WriteResult(CliContext context, TenantResponse workspace, bool deleted)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new WorkspaceDeleteResult(workspace.Id, workspace.Slug, deleted));
        }
    }
}
