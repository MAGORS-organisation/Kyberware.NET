using System.CommandLine;

using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Links;

/// <summary>The tool commands of <c>kyberware links</c>: <c>import</c>, <c>qr</c> and <c>test</c>.</summary>
internal sealed partial class LinksModule
{
    /// <summary>Adds <c>import</c>, <c>qr</c> and <c>test</c>, in this order.</summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddToolCommands(Command links, CliServices services)
    {
        links.Subcommands.Add(LinkImportCommand.Create(services));
        links.Subcommands.Add(LinkQrCommand.Create(services));
        links.Subcommands.Add(LinkTestCommand.Create(services));
    }
}
