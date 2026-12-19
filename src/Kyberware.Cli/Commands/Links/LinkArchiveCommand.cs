using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links archive &lt;link&gt;</c>: switches a link off (<c>POST /api/v1/links/{id}/archive</c>,
/// without a body). The slug stays reserved and the history readable; <c>links edit --activate</c>
/// switches it on again, so no confirmation is asked.
/// </summary>
/// <remarks>
/// A link that is already switched off is left alone: archiving it again would only add a version.
/// </remarks>
internal sealed class LinkArchiveCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Switch a link off. Its slug stays reserved and its history stays readable.";

    /// <summary>The <c>&lt;link&gt;</c> argument.</summary>
    private readonly Argument<string?> _link = LinkOptionFactory.LinkArgument();

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

    /// <summary>Builds <c>kyberware links archive</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        LinkArchiveCommand archive = new();
        Command command = new("archive", Description);
        command.Arguments.Add(archive._link);
        command.Options.Add(archive._domain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => archive.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Archives the link.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_link) ?? string.Empty;
        string? domainText = context.Parse.GetValue(_domain);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        ResolvedLink resolved = await new LinkResolver(api, new DomainResolver(api)).ResolveAsync(reference, domainText, cancellationToken);
        LinkResponse link = resolved.Link;

        if (!link.IsActive)
        {
            context.Output.Info("Link " + LinkDisplay.ShortLink(link) + " is already archived.");
            LinkColumns.WriteDocument(context.Output, link, context.Now);
            return ExitCodes.Success;
        }

        LinkUpdate update = await LinkUpdater.ArchiveAsync(context, api, link, cancellationToken);
        if (context.Output.Format != OutputFormat.Table)
        {
            LinkColumns.WriteDocument(context.Output, update.After, context.Now);
            return ExitCodes.Success;
        }

        context.Output.Success("Link " + LinkDisplay.ShortLink(update.After) + " archived. It now answers 404.");
        context.Output.Info("Switch it back on with `kyberware links edit " + LinkDisplay.HintReference(resolved) + " --activate`.");
        return ExitCodes.Success;
    }
}
