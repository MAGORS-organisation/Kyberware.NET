using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links delete &lt;link&gt;</c>: deletes a link and its history
/// (<c>DELETE /api/v1/links/{id}</c>). This cannot be undone, so in a terminal the user types the slug
/// to confirm; <c>--yes</c> skips the question, and without a terminal <c>--yes</c> is required.
/// </summary>
/// <remarks>
/// The server refuses with 409 <c>write-conflict</c> while an abuse report on the link is not closed
/// (rejected or resolved); the delete is not retried, and the hint names <c>kyberware abuse reports</c>
/// and suggests archiving the link instead.
/// </remarks>
internal sealed class LinkDeleteCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Delete a link and its history. Asks you to type its slug unless --yes is given.";

    /// <summary>The <c>&lt;link&gt;</c> argument.</summary>
    private readonly Argument<string?> _link = LinkOptionFactory.LinkArgument();

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

    /// <summary>Builds <c>kyberware links delete</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        LinkDeleteCommand delete = new();
        Command command = new("delete", Description);
        command.Arguments.Add(delete._link);
        command.Options.Add(delete._domain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => delete.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Deletes the link after the confirmation.</summary>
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
        LinkGuards.EnsureWritable(link);

        string shortLink = LinkDisplay.ShortLink(link);
        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            "delete " + shortLink + " and its history (its slug becomes free again; this cannot be undone)",
            link.Slug,
            "Deleting link " + shortLink,
            "delete",
            cancellationToken);
        if (!confirmed)
        {
            context.Output.Info("Link " + shortLink + " was kept.");
            WriteResult(context, link, deleted: false);
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(HttpMethod.Delete, LinkApi.Link(link.Id), IdempotencyKeys.New(), cancellationToken);
        }
        catch (KyberwareApiException ex) when (LinkUpdater.IsWriteConflict(ex))
        {
            throw new CliException(
                ProblemTranslator.Translate(ex).Message,
                ExitCodes.InvalidData,
                "A link with an abuse report that is not closed (rejected or resolved) cannot be deleted; "
                    + "`kyberware abuse reports` shows it. Archive the link instead: `kyberware links archive "
                    + LinkDisplay.HintReference(resolved) + "`.",
                ex);
        }

        if (context.IsMachineFormat)
        {
            WriteResult(context, link, deleted: true);
        }
        else
        {
            context.Output.Success("Link " + shortLink + " deleted.");
        }

        return ExitCodes.Success;
    }

    /// <summary>Writes the <see cref="LinkDeleteResult"/> document in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="link">The link.</param>
    /// <param name="deleted">Whether it was deleted.</param>
    private static void WriteResult(CliContext context, LinkResponse link, bool deleted)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new LinkDeleteResult(link.Id, link.ShortUrl, deleted));
        }
    }
}
