using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links get &lt;link&gt;</c>: one link with its details and its routing rules, and a
/// warning when the edge would not serve it.
/// </summary>
/// <remarks>
/// The table names the link's template by its name, read from the server; a template that was deleted
/// shows its id with <c>(deleted)</c>, one the key may not read its id alone. JSON and YAML print the
/// link as the server returned it, CSV one row with the columns of <c>links list</c>.
/// </remarks>
internal sealed class LinkGetCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Show one link: its target, status, tags and routing rules.";

    /// <summary>The <c>&lt;link&gt;</c> argument.</summary>
    private readonly Argument<string?> _link = LinkOptionFactory.LinkArgument();

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

    /// <summary>Builds <c>kyberware links get</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        LinkGetCommand get = new();
        Command command = new("get", Description);
        command.Arguments.Add(get._link);
        command.Options.Add(get._domain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => get.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Shows the link.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_link) ?? string.Empty;
        string? domainText = context.Parse.GetValue(_domain);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver domains = new(api);
        ResolvedLink resolved = await new LinkResolver(api, domains).ResolveAsync(reference, domainText, cancellationToken);
        LinkResponse link = resolved.Link;

        // Read before anything is written, so a failed read leaves no half output. The domain list only
        // feeds a warning: a key that may not read it gets none.
        DomainResponse? domain = await domains.TryGetAsync(link.DomainId, cancellationToken);
        if (context.Output.Format == OutputFormat.Table)
        {
            string? template = link.CampaignId is Guid campaignId
                ? await DescribeTemplateAsync(api, campaignId, cancellationToken)
                : null;
            context.Output.WriteDetails(link, LinkDetailRows.For(link, context.Now, context.LocalTimeZone, template));
            context.Output.WriteSectionLines(LinkDetailRows.RoutingHeading, RuleDescriber.Describe(link.RoutingRules));
        }
        else
        {
            LinkColumns.WriteDocument(context.Output, link, context.Now);
        }

        if (LinkStatus.ServeWarning(link, context.Now, context.LocalTimeZone) is { } serveWarning)
        {
            context.Output.Warning(serveWarning);
        }

        if (LinkStatus.DomainWarning(domain) is { } domainWarning)
        {
            context.Output.Warning(domainWarning);
        }

        return ExitCodes.Success;
    }

    /// <summary>The Template row: <c>&lt;name&gt; (&lt;id&gt;)</c>, <c>&lt;id&gt; (deleted)</c> after a 404, the id alone after a 403.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="id">The template id the link names.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The row value.</returns>
    private static async Task<string> DescribeTemplateAsync(KyberwareApiClient api, Guid id, CancellationToken cancellationToken)
    {
        string text = id.ToString("D", CultureInfo.InvariantCulture);
        try
        {
            LinkTemplateResponse template = await api.GetAsync<LinkTemplateResponse>(LinkApi.Template(id), null, cancellationToken);
            return template.Name + " (" + text + ")";
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            return text + " (deleted)";
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            return text;
        }
    }
}
