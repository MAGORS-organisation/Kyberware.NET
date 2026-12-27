using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains remove &lt;domain&gt;</c>: removes a domain that has no links, with its app
/// pairings and check history (<c>DELETE /api/v1/domains/{id}</c>). This cannot be undone, so in a
/// terminal the user types the host to confirm; <c>--yes</c> skips the question, and without a terminal
/// <c>--yes</c> is required.
/// </summary>
/// <remarks>
/// The server refuses to remove a domain that still has links (409 <c>domain-in-use</c>), and a link
/// cannot move to another domain. So before asking, the command looks for a link on the domain, archived
/// ones included; a key that may not read links skips that check and the server decides.
/// </remarks>
internal sealed class DomainRemoveCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description =
        "Remove a domain that has no links, with its check history. Asks you to type its host unless --yes is given.";

    /// <summary>The <c>&lt;domain&gt;</c> argument.</summary>
    private readonly Argument<string?> _domain = DomainArgument.Create();

    /// <summary>Builds <c>kyberware domains remove</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        DomainRemoveCommand remove = new();
        Command command = new("remove", Description);
        command.Arguments.Add(remove._domain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => remove.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>The hint for a domain that still has links: delete them first, and where to see them.</summary>
    /// <param name="host">The host.</param>
    /// <returns>The hint.</returns>
    internal static string LinksHint(string host) =>
        "Delete its links first; `kyberware links list --domain " + host + " --all` shows them.";

    /// <summary>Removes the domain after the checks and the confirmation.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_domain) ?? string.Empty;

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver resolver = new(api, AccessDenied.ChangeDomains);
        DomainResponse domain = await resolver.ResolveAsync(reference, cancellationToken);
        IReadOnlyList<DomainResponse> all = await resolver.ListAsync(cancellationToken);
        string host = domain.Host;

        if (await HasLinksAsync(context, api, domain, cancellationToken))
        {
            throw new CliException(host + " still has links, so it cannot be removed.", ExitCodes.InvalidData, LinksHint(host));
        }

        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            "remove domain " + host + " (its app pairings and check history go too; this cannot be undone)",
            host,
            "Removing domain " + host,
            "remove",
            cancellationToken);
        if (!confirmed)
        {
            context.Output.Info("Domain " + host + " was kept.");
            WriteResult(context, domain, removed: false);
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(HttpMethod.Delete, DomainApi.Domain(domain.Id), IdempotencyKeys.New(), cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeDomains(ex);
        }
        catch (KyberwareApiException ex) when (string.Equals(ex.Problem?.Type, ProblemCodes.DomainInUse, StringComparison.Ordinal))
        {
            throw ProblemTranslator.WithHint(ex, LinksHint(host));
        }

        WriteResult(context, domain, removed: true);
        context.Output.Success("Domain " + host + " removed.");

        DomainResponse? next = all.FirstOrDefault(other => other.Id != domain.Id);
        if (domain.IsDefault && next is not null)
        {
            context.Output.Info(
                host + " was the default domain. Choose another: `kyberware domains edit " + next.Host + " --default`");
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Whether the domain has a link, archived or not:
    /// <c>GET /api/v1/links?domain_id=&lt;id&gt;&amp;include_quarantined=true&amp;limit=1</c>.
    /// </summary>
    /// <param name="context">The context of the invocation, for the <c>--verbose</c> line.</param>
    /// <param name="api">The API client.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>
    /// <see langword="true"/> when the server listed a link; <see langword="false"/> when it listed none, or
    /// answered 403 or 404 (the check is skipped and the server decides).
    /// </returns>
    private static async Task<bool> HasLinksAsync(
        CliContext context,
        KyberwareApiClient api,
        DomainResponse domain,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            [LinkApi.DomainId] = domain.Id.ToString("D", CultureInfo.InvariantCulture),
            [LinkApi.IncludeQuarantined] = "true",
            ["limit"] = "1",
        };

        try
        {
            PagedResponse<LinkResponse> page = await api.GetAsync<PagedResponse<LinkResponse>>(LinkApi.Links, query, cancellationToken);
            return page.Items is { Count: > 0 };
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 403 or 404)
        {
            if (context.Verbose)
            {
                context.WriteVerbose("Could not check the links of " + domain.Host + "; the server decides.");
            }

            return false;
        }
    }

    /// <summary>Writes the <see cref="DomainRemoveResult"/> document in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="removed">Whether it was removed.</param>
    private static void WriteResult(CliContext context, DomainResponse domain, bool removed)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new DomainRemoveResult(domain.Id, domain.Host, removed));
        }
    }
}
