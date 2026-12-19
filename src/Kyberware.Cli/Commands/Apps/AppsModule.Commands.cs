using System.CommandLine;

using Kyberware.Cli.Commands.Apps.SdkKeys;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>The commands of <c>kyberware apps</c>: list, get, add, edit, remove and the <c>sdk-keys</c> group.</summary>
internal sealed partial class AppsModule
{
    /// <summary>
    /// Adds <c>list</c>, <c>get</c>, <c>add</c>, <c>edit</c>, <c>remove</c> and the <c>sdk-keys</c> group
    /// to <c>kyberware apps</c>, in this order.
    /// </summary>
    /// <param name="group">The <c>apps</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(AppListCommand.Create(services));
        group.Subcommands.Add(AppGetCommand.Create(services));
        group.Subcommands.Add(AppAddCommand.Create(services));
        group.Subcommands.Add(AppEditCommand.Create(services));
        group.Subcommands.Add(AppRemoveCommand.Create(services));
        group.Subcommands.Add(SdkKeyCommands.Create(services));
    }
}
