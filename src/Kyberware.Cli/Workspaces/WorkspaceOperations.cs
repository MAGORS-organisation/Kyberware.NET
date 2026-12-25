using Kyberware.Cli.Commands.Workspaces;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The changes of <c>workspace edit</c> (<c>PATCH /api/v1/tenants/me</c>) and <c>workspaces edit</c>
/// (<c>PATCH /api/v1/tenants/{id}</c>), each with the changed members only, and the lines that report them.
/// </summary>
internal static class WorkspaceOperations
{
    /// <summary>
    /// Sends the changes of the workspace of the credential in use (<c>PATCH /api/v1/tenants/me</c>) with a fresh
    /// idempotency key and the full retry policy, as <see cref="UpdateAsync"/> does for any workspace.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="changes">The members that change; at least one, and never the status.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The workspace as the server answered it.</returns>
    /// <exception cref="CliException">
    /// The caller may not change the workspace (<see cref="AccessDenied.ChangeWorkspace"/>, exit code 4), or the server
    /// no longer has it (M11, <see cref="WorkspaceProblems.OwnGone"/>, exit code 3).
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other refusal, for example 400 for a value the server does not accept.</exception>
    public static async Task<TenantResponse> UpdateOwnAsync(
        KyberwareApiClient api,
        WorkspaceChanges changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(changes);

        try
        {
            return await api.SendAsync<UpdateOwnTenantRequest, TenantResponse>(
                HttpMethod.Patch,
                WorkspaceApi.Own,
                changes.ToOwnRequest(),
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeWorkspace(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw WorkspaceProblems.OwnGone(ex);
        }
    }

    /// <summary>
    /// Sends the changes (<c>PATCH /api/v1/tenants/{id}</c>) with a fresh idempotency key; the full retry
    /// policy applies, because the server's idempotency filter makes a repeat harmless.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="workspace">The workspace as it is.</param>
    /// <param name="changes">The members that change; at least one.</param>
    /// <param name="operatorAction">The action of the operator refusal, for example <c>change workspaces</c>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The workspace as the server answered it.</returns>
    /// <exception cref="CliException">
    /// The caller is not the instance operator (<see cref="AccessDenied.InstanceOperator"/>, exit code 4); the
    /// workspace is no longer there (M10, exit code 3); or it operates the server and cannot be suspended (M9,
    /// exit code 5).
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other refusal, for example 400 for a value the server does not accept.</exception>
    public static async Task<TenantResponse> UpdateAsync(
        KyberwareApiClient api,
        TenantResponse workspace,
        WorkspaceChanges changes,
        string operatorAction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentException.ThrowIfNullOrWhiteSpace(operatorAction);

        try
        {
            return await api.SendAsync<UpdateTenantRequest, TenantResponse>(
                HttpMethod.Patch,
                WorkspaceApi.Tenant(workspace.Id),
                changes.ToRequest(),
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.InstanceOperator(operatorAction, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw WorkspaceProblems.Gone(WorkspaceDisplay.Slug(workspace), ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 409 && ex.Problem?.Type == ProblemCodes.WriteConflict)
        {
            throw WorkspaceProblems.OperatorProtected(WorkspaceDisplay.Slug(workspace), "suspend", ex);
        }
    }

    /// <summary>
    /// Reports a change: in JSON, YAML and CSV the workspace as the server answered it on standard output; then
    /// <c>✓ Workspace &lt;slug&gt; updated.</c>, <c>Changed: &lt;names&gt;.</c>, and what a new consent mode or
    /// status means from now on.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="updated">The workspace as the server answered the change.</param>
    /// <param name="changes">The members that were sent.</param>
    public static void WriteUpdated(CliContext context, TenantResponse updated, WorkspaceChanges changes)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(changes);

        if (context.IsMachineFormat)
        {
            WorkspaceColumns.WriteDocument(context.Output, updated, context.LocalTimeZone);
        }

        string slug = WorkspaceDisplay.Slug(updated);
        context.Output.Success("Workspace " + slug + " updated.");
        context.Output.Info("Changed: " + string.Join(", ", changes.Names) + ".");
        if (changes.ConsentMode is { } mode)
        {
            string meaning = ConsentModes.Meaning(mode) ?? mode;
            context.Output.Info("Consent mode " + mode + " applies from now on: " + meaning + ".");
        }

        if (string.Equals(changes.Status, WorkspaceStatus.Suspended, StringComparison.OrdinalIgnoreCase))
        {
            context.Output.Warning(
                "The API keys, SDK keys and sign-ins of " + slug + " stop working now, and its links answer 404. Make it active again"
                    + " with `kyberware workspaces edit " + slug + " --activate`.");
        }
        else if (string.Equals(changes.Status, WorkspaceStatus.Active, StringComparison.OrdinalIgnoreCase))
        {
            context.Output.Info("The API keys, SDK keys, sign-ins and links of " + slug + " work again.");
        }
    }
}
