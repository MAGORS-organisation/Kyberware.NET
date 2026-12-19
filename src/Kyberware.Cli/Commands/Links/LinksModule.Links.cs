using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Links;

/// <summary>The link commands of the <c>links</c> command tree: list, get, create, edit, archive, delete and versions.</summary>
internal sealed partial class LinksModule
{
    /// <summary>
    /// Adds <c>list</c>, <c>get</c>, <c>create</c>, <c>edit</c>, <c>archive</c>, <c>delete</c> and
    /// <c>versions</c> to <c>kyberware links</c>, in this order.
    /// </summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddLinkCommands(Command links, CliServices services)
    {
        links.Subcommands.Add(LinkListCommand.Create(services));
        links.Subcommands.Add(LinkGetCommand.Create(services));
        links.Subcommands.Add(LinkCreateCommand.Create(services));
        links.Subcommands.Add(LinkEditCommand.Create(services));
        links.Subcommands.Add(LinkArchiveCommand.Create(services));
        links.Subcommands.Add(LinkDeleteCommand.Create(services));
        links.Subcommands.Add(LinkVersionsCommand.Create(services));
    }
}
