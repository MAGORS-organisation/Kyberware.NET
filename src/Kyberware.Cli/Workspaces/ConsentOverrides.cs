using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The warning after the consent mode of the own workspace was widened: a domain can only tighten the
/// workspace's mode, so a domain whose own mode ranks below the new one keeps collecting less, and
/// <c>--consent-mode full</c> silently does not reach its links.
/// </summary>
/// <remarks>
/// The domain list is a courtesy read after the change was saved: a key that may not read it, a server
/// error or no answer gives no warning, only a <c>--verbose</c> line, and the command still succeeds.
/// </remarks>
internal static class ConsentOverrides
{
    /// <summary>The most domains the warning names; the rest are counted.</summary>
    public const int MaxListed = 5;

    /// <summary>The <c>--verbose</c> line when the domains cannot be read.</summary>
    public const string NotChecked = "Could not read the domains, so their own consent modes were not checked.";

    /// <summary>
    /// Warns about the domains whose own consent mode stays tighter than a widened workspace mode, in the
    /// order of the domain list (by host). Does nothing when the mode was not widened.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="previousMode">The consent mode before the change.</param>
    /// <param name="newMode">The consent mode after the change.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes when the warning, if any, is written.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task WarnAsync(
        CliContext context,
        KyberwareApiClient api,
        string previousMode,
        string newMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(previousMode);
        ArgumentNullException.ThrowIfNull(newMode);

        int? rank = ConsentModes.Rank(newMode);
        if (rank is not int newRank || !(newRank > ConsentModes.Rank(previousMode)))
        {
            return;
        }

        IReadOnlyList<DomainResponse>? domains;
        try
        {
            domains = await new DomainResolver(api, AccessDenied.ReadDomains, retryOnRateLimit: true).TryListAsync(cancellationToken);
        }
        catch (KyberwareApiException)
        {
            domains = null;
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.ServerError)
        {
            domains = null;
        }

        if (domains is null)
        {
            if (context.Verbose)
            {
                context.WriteVerbose(NotChecked);
            }

            return;
        }

        List<DomainResponse> tighter =
        [
            .. domains.Where(domain => ConsentModes.Rank(domain.ConsentModeOverride) is int own && own < newRank),
        ];
        if (tighter.Count > 0)
        {
            context.Output.Warning(Warning(tighter));
        }
    }

    /// <summary>The warning for the domains that keep a tighter consent mode of their own.</summary>
    /// <param name="tighter">The domains, in the order of the domain list; at least one.</param>
    /// <returns>The warning.</returns>
    internal static string Warning(List<DomainResponse> tighter)
    {
        ArgumentNullException.ThrowIfNull(tighter);

        string first = WorkspaceDisplay.Text(tighter[0].Host);
        string inherit = "`kyberware domains edit " + first + " --consent-mode inherit`";
        if (tighter.Count == 1)
        {
            return first + " keeps its own consent mode " + WorkspaceDisplay.Text(tighter[0].ConsentModeOverride)
                + ", because a domain can only tighten the workspace's consent mode. " + inherit + " makes it follow the workspace.";
        }

        IEnumerable<string> listed = tighter
            .Take(MaxListed)
            .Select(domain => WorkspaceDisplay.Text(domain.Host) + " (" + WorkspaceDisplay.Text(domain.ConsentModeOverride) + ")");
        string list = string.Join(", ", listed);
        if (tighter.Count > MaxListed)
        {
            list += ", and " + DisplayFormat.Count(tighter.Count - MaxListed) + " more";
        }

        return DisplayFormat.Count(tighter.Count) + " domains keep a tighter consent mode of their own: " + list
            + ". A domain can only tighten the workspace's consent mode; " + inherit + " makes " + first + " follow the workspace.";
    }
}
