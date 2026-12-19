using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspaces</c>: every workspace on the server, managed by the instance operator.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>WorkspacesModule.Commands.cs</c>), so the tree is wired without editing this file. They are
/// added in help order: list, create, edit, delete. Without that file the group has no subcommands.
/// </remarks>
internal sealed partial class WorkspacesModule : ICommandModule
{
    /// <summary>The description of <c>kyberware workspaces</c> in help.</summary>
    internal const string Description = "Manage every workspace on the server. Instance operator only.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command workspaces = new("workspaces", Description);
        AddCommands(workspaces, services);
        root.Subcommands.Add(workspaces);
    }

    /// <summary>
    /// Adds <c>list</c>, <c>create</c>, <c>edit</c> and <c>delete</c>, in this order
    /// (<c>WorkspacesModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>workspaces</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
