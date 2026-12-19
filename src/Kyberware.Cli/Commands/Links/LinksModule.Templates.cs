using System.CommandLine;

using Kyberware.Cli.Commands.Links.Templates;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Links;

/// <summary>The <c>kyberware links templates</c> part of the <c>links</c> command tree.</summary>
internal sealed partial class LinksModule
{
    /// <summary>Adds the <c>templates</c> command group: list, get, create, edit and delete.</summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddTemplateCommands(Command links, CliServices services)
    {
        links.Subcommands.Add(TemplateCommands.Create(services));
    }
}
