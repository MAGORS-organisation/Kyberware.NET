using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Keys;

/// <summary>The subcommands of <c>kyberware keys</c>.</summary>
internal sealed partial class KeysModule
{
    /// <summary>Adds <c>list</c>, <c>create</c> and <c>revoke</c>, in this order.</summary>
    /// <param name="group">The <c>keys</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(KeyListCommand.Create(services));
        group.Subcommands.Add(KeyCreateCommand.Create(services));
        group.Subcommands.Add(KeyRevokeCommand.Create(services));
    }
}
