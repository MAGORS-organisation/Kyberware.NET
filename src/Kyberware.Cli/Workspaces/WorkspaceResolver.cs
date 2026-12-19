using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// Finds the workspace a <c>&lt;workspace&gt;</c> argument names and reads the workspace lists of the
/// server: a whole id directly (<c>GET /api/v1/tenants/{id}</c>), anything else in the list with the deleted
/// workspaces (<c>GET /api/v1/tenants?includeDeleted=true</c>, read once): the folded slug first, then the
/// short form of an id (its last hex digits).
/// </summary>
/// <remarks>
/// <para>
/// Deleted workspaces are found on purpose, so a command can say "is deleted" instead of "not found". A
/// slug can look like a short id (<c>7e9f1a2b</c> is a valid slug); the slug always wins. A text shorter than
/// a short id is a slug here (slugs start at 3 characters), so it ends in "not found" rather than in the
/// "too short" usage error of other short ids.
/// </para>
/// <para>
/// The list routes need the instance operator; a 403 on any read becomes the command's own refusal (the
/// forbidden factory). Every read waits out a 429 (<c>retryOnRateLimit</c>).
/// </para>
/// </remarks>
internal sealed class WorkspaceResolver
{
    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Turns a 403 into the command's refusal.</summary>
    private readonly Func<Exception?, CliException> _forbidden;

    /// <summary>The lists read so far, by whether they include deleted workspaces.</summary>
    private readonly Dictionary<bool, IReadOnlyList<TenantResponse>> _lists = new();

    /// <summary>Creates the resolver.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="forbidden">
    /// Turns a 403 into the command's refusal, for example
    /// <c>ex =&gt; AccessDenied.InstanceOperator("delete workspaces", ex)</c>.
    /// </param>
    public WorkspaceResolver(KyberwareApiClient api, Func<Exception?, CliException> forbidden)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(forbidden);
        _api = api;
        _forbidden = forbidden;
    }

    /// <summary>Finds the workspace a reference names.</summary>
    /// <param name="reference">The reference as typed: a slug, a whole id or the last 8 or more hex digits of an id.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The workspace, deleted ones included.</returns>
    /// <exception cref="CliException">
    /// The reference is empty (M1) or names several workspaces by the end of their ids (exit code
    /// <see cref="ExitCodes.Usage"/>); there is no such workspace (M2, M3, exit code <see cref="ExitCodes.NotFound"/>);
    /// or the server refused the read (the forbidden factory's failure).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server failed the read for another reason.</exception>
    public async Task<TenantResponse> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        string text = WorkspaceInputs.ParseReference(reference);

        if (Guid.TryParse(text, out Guid id))
        {
            try
            {
                return await _api.GetAsync<TenantResponse>(WorkspaceApi.Tenant(id), null, cancellationToken, retryOnRateLimit: true);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 403)
            {
                throw _forbidden(ex);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 404)
            {
                throw WorkspaceProblems.NotFoundById(id, ex);
            }
        }

        IReadOnlyList<TenantResponse> all = await ListAsync(includeDeleted: true, cancellationToken);
        string folded = WorkspaceInputs.FoldSlug(text);
        foreach (TenantResponse workspace in all)
        {
            if (string.Equals(workspace.Slug, folded, StringComparison.Ordinal))
            {
                return workspace;
            }
        }

        if (ShortId.IsShortForm(text))
        {
            IReadOnlyList<TenantResponse> matches = ShortId.Match(all, workspace => workspace.Id, text);
            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count > 1)
            {
                throw new CliException(
                    "Several workspaces have ids that end with " + WorkspaceInputs.Echo(text) + ": "
                        + string.Join(", ", matches.Select(workspace => workspace.Id.ToString("D", CultureInfo.InvariantCulture))) + ".",
                    ExitCodes.Usage,
                    "Name the workspace by its whole id.");
            }
        }

        throw WorkspaceProblems.NotFound(text, listAtCap: all.Count >= WorkspaceApi.ListLimit);
    }

    /// <summary>
    /// The workspaces of the server, oldest first, at most <see cref="WorkspaceApi.ListLimit"/>; read once per
    /// kind of list.
    /// </summary>
    /// <param name="includeDeleted">Whether deleted workspaces are listed too (<c>includeDeleted=true</c>).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The workspaces as the server lists them.</returns>
    /// <exception cref="CliException">The server refused the list (the forbidden factory's failure), or could not be reached.</exception>
    /// <exception cref="KyberwareApiException">The server failed the list for another reason.</exception>
    public async Task<IReadOnlyList<TenantResponse>> ListAsync(bool includeDeleted, CancellationToken cancellationToken)
    {
        if (_lists.TryGetValue(includeDeleted, out IReadOnlyList<TenantResponse>? cached))
        {
            return cached;
        }

        Dictionary<string, string?>? query = includeDeleted
            ? new Dictionary<string, string?>(StringComparer.Ordinal) { [WorkspaceApi.IncludeDeleted] = "true" }
            : null;
        PagedResponse<TenantResponse> page;
        try
        {
            page = await _api.GetAsync<PagedResponse<TenantResponse>>(
                WorkspaceApi.Tenants,
                query,
                cancellationToken,
                retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw _forbidden(ex);
        }

        IReadOnlyList<TenantResponse> items = page.Items ?? [];
        _lists[includeDeleted] = items;
        return items;
    }

    /// <summary>Reads the workspace of the credential in use (<c>GET /api/v1/tenants/me</c>).</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The workspace.</returns>
    /// <exception cref="CliException">
    /// The key may not read the workspace (<see cref="AccessDenied.ReadWorkspace"/>), or the server no longer has
    /// it (M11, <see cref="WorkspaceProblems.OwnGone"/>).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server failed the read for another reason.</exception>
    public static async Task<TenantResponse> GetOwnAsync(KyberwareApiClient api, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);

        try
        {
            return await api.GetAsync<TenantResponse>(WorkspaceApi.Own, null, cancellationToken, retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ReadWorkspace(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw WorkspaceProblems.OwnGone(ex);
        }
    }

    /// <summary>
    /// Reads the workspace of the credential in use when it can: any failure but cancellation gives
    /// <see langword="null"/> and, with <c>--verbose</c>, a line that says what follows from it. A key with
    /// <c>tenants:write</c> but not <c>tenants:read</c> passes the operator routes and still gets 403 here.
    /// </summary>
    /// <param name="context">The context of the invocation, for the <c>--verbose</c> line.</param>
    /// <param name="api">The API client.</param>
    /// <param name="verboseLine">The <c>--verbose</c> line when the read fails.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The workspace, or <see langword="null"/> when it could not be read.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<TenantResponse?> TryGetOwnAsync(
        CliContext context,
        KyberwareApiClient api,
        string verboseLine,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(verboseLine);

        try
        {
            return await api.GetAsync<TenantResponse>(WorkspaceApi.Own, null, cancellationToken, retryOnRateLimit: true);
        }
        catch (Exception ex) when (ex is KyberwareApiException or CliException)
        {
            if (context.Verbose)
            {
                context.WriteVerbose(verboseLine);
            }

            return null;
        }
    }
}
