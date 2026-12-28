using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// Refuses to suspend or delete the caller's own workspace, before any question and also with <c>--yes</c>.
/// </summary>
/// <remarks>
/// <para>
/// A caller that passes the operator rule of the server is either the workspace that operates it, which the
/// server protects itself (409), or, in single-workspace mode with no operator known, the only workspace that is
/// not deleted, which the server would let suspend or delete itself. Afterwards no key or sign-in would
/// authenticate, so nobody could make it active again: a lockout of the whole server.
/// </para>
/// <para>
/// The guard reads the workspace of the credential (<c>GET /api/v1/tenants/me</c>). When that read fails, for
/// example for a key with <c>tenants:write</c> but not <c>tenants:read</c> (scopes imply nothing), the list of
/// the workspaces that are not deleted decides: the caller's own workspace is active, so it is always in that
/// list, and a list that holds only the target shows that the target is the caller's own. The guard passes
/// only when that list shows another workspace, never on a failed read.
/// </para>
/// </remarks>
internal static class WorkspaceGuard
{
    /// <summary>The <c>--verbose</c> line when the workspace of the credential cannot be read.</summary>
    public const string ListDecides = "Could not read the workspace of this key, so the list of workspaces decides.";

    /// <summary>Checks that a workspace may be suspended or deleted.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="resolver">The resolver of the command, whose forbidden factory words a refused list.</param>
    /// <param name="target">The workspace to suspend or delete.</param>
    /// <param name="verb"><c>suspend</c> or <c>delete</c>.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>A task that completes when the workspace may be changed.</returns>
    /// <exception cref="CliException">
    /// The target is the caller's own workspace (M9) or the only workspace that is not deleted (M14), exit code
    /// <see cref="ExitCodes.InvalidData"/>; or the list could not be read (the resolver's refusal, or a failure
    /// to reach the server).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server failed the list for another reason.</exception>
    public static async Task CheckAsync(
        CliContext context,
        KyberwareApiClient api,
        WorkspaceResolver resolver,
        TenantResponse target,
        string verb,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);

        string slug = WorkspaceDisplay.Slug(target);
        TenantResponse? own = await WorkspaceResolver.TryGetOwnAsync(context, api, ListDecides, cancellationToken);
        if (own is not null)
        {
            if (own.Id == target.Id)
            {
                throw WorkspaceProblems.OperatorProtected(slug, verb, null);
            }

            return;
        }

        IReadOnlyList<TenantResponse> workspaces = await resolver.ListAsync(includeDeleted: false, cancellationToken);
        bool another = workspaces.Any(workspace => workspace.Id != target.Id && !WorkspaceStatus.IsDeleted(workspace));
        if (!another)
        {
            throw WorkspaceProblems.LastWorkspace(slug, verb);
        }
    }
}
