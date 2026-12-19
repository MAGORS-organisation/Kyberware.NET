using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>The commands of <c>kyberware workspace</c>: show and edit.</summary>
internal sealed partial class WorkspaceModule
{
    /// <summary>Adds <c>show</c> and <c>edit</c> to <c>kyberware workspace</c>, in this order.</summary>
    /// <param name="group">The <c>workspace</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(WorkspaceShowCommand.Create(services));
        group.Subcommands.Add(WorkspaceEditCommand.Create(services));
    }
}
