using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspace</c>: the workspace the profile is signed in to.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>WorkspaceModule.Commands.cs</c>), so the tree is wired without editing this file. They are added
/// in help order: show, edit. Without that file the group has no subcommands.
/// </remarks>
internal sealed partial class WorkspaceModule : ICommandModule
{
    /// <summary>The description of <c>kyberware workspace</c> in help.</summary>
    internal const string Description = "Show and change the workspace you are signed in to.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command workspace = new("workspace", Description);
        AddCommands(workspace, services);
        root.Subcommands.Add(workspace);
    }

    /// <summary>Adds <c>show</c> and <c>edit</c>, in this order (<c>WorkspaceModule.Commands.cs</c>).</summary>
    /// <param name="group">The <c>workspace</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
