using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>The commands of the <c>domains</c> command tree: list, get, add, edit, remove, verify and history.</summary>
internal sealed partial class DomainsModule
{
    /// <summary>
    /// Adds <c>list</c>, <c>get</c>, <c>add</c>, <c>edit</c>, <c>remove</c>, <c>verify</c> and
    /// <c>history</c> to <c>kyberware domains</c>, in this order.
    /// </summary>
    /// <param name="group">The <c>domains</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(DomainListCommand.Create(services));
        group.Subcommands.Add(DomainGetCommand.Create(services));
        group.Subcommands.Add(DomainAddCommand.Create(services));
        group.Subcommands.Add(DomainEditCommand.Create(services));
        group.Subcommands.Add(DomainRemoveCommand.Create(services));
        group.Subcommands.Add(DomainVerifyCommand.Create(services));
        group.Subcommands.Add(DomainHistoryCommand.Create(services));
    }
}
