using System.CommandLine;

using Kyberware.Cli.Commands.Links.Rules;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Links;

/// <summary>The part of <see cref="LinksModule"/> that adds <c>kyberware links rules</c>.</summary>
internal sealed partial class LinksModule
{
    /// <summary>Adds the <c>rules</c> command group: show, edit, add, remove and move.</summary>
    /// <param name="links">The <c>links</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddRuleCommands(Command links, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(services);

        links.Subcommands.Add(RuleCommands.Create(services));
    }
}
