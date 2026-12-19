using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// The slugs of the server's workspaces, so the operator's abuse commands name a report's workspace by slug.
/// One read of the workspace list, deleted workspaces included; when it fails, the workspaces are named by
/// their short ids instead.
/// </summary>
internal static class WorkspaceSlugs
{
    /// <summary>
    /// Reads <c>GET /api/v1/tenants?includeDeleted=true</c> (at most <see cref="WorkspaceApi.ListLimit"/>
    /// workspaces; a 429 is waited out). An answer outside 2xx other than 401 gives no slugs and writes a
    /// <c>--verbose</c> line; a 401 and a server that cannot be reached end the command.
    /// </summary>
    /// <param name="context">The context of the invocation, for the <c>--verbose</c> line.</param>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The slugs by workspace id, or <see langword="null"/> when the list could not be read.</returns>
    /// <exception cref="KyberwareApiException">The server answered 401.</exception>
    /// <exception cref="CliException">The server could not be reached.</exception>
    public static async Task<IReadOnlyDictionary<Guid, string>?> TryReadAsync(
        CliContext context,
        KyberwareApiClient api,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);

        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            [WorkspaceApi.IncludeDeleted] = "true",
        };

        PagedResponse<TenantResponse> page;
        try
        {
            page = await api.GetAsync<PagedResponse<TenantResponse>>(WorkspaceApi.Tenants, query, cancellationToken, retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode != 401)
        {
            if (context.Verbose)
            {
                context.WriteVerbose(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Could not read the workspace list (HTTP {ex.StatusCode}), so workspaces are shown by their short ids."));
            }

            return null;
        }

        Dictionary<Guid, string> slugs = [];
        foreach (TenantResponse workspace in page.Items ?? [])
        {
            if (workspace is not null && !string.IsNullOrWhiteSpace(workspace.Slug))
            {
                slugs[workspace.Id] = workspace.Slug;
            }
        }

        return slugs;
    }
}
