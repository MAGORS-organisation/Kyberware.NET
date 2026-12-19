using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>The commands of <c>kyberware workspaces</c>: list, create, edit and delete.</summary>
internal sealed partial class WorkspacesModule
{
    /// <summary>Adds <c>list</c>, <c>create</c>, <c>edit</c> and <c>delete</c> to <c>kyberware workspaces</c>, in this order.</summary>
    /// <param name="group">The <c>workspaces</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(WorkspacesListCommand.Create(services));
        group.Subcommands.Add(WorkspacesCreateCommand.Create(services));
        group.Subcommands.Add(WorkspacesEditCommand.Create(services));
        group.Subcommands.Add(WorkspacesDeleteCommand.Create(services));
    }
}
