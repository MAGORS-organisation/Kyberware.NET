using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// <c>kyberware apps</c>: the mobile apps the workspace's links open, and the SDK keys of each app.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>AppsModule.Commands.cs</c>), so the tree is wired without editing this file. They are added in
/// help order: list, get, add, edit, remove, sdk-keys. Without that file the group has no
/// subcommands.
/// </remarks>
internal sealed partial class AppsModule : ICommandModule
{
    /// <summary>The description of <c>kyberware apps</c> in help.</summary>
    internal const string Description = "Register the mobile apps your links open, and their SDK keys.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command apps = new("apps", Description);
        AddCommands(apps, services);
        root.Subcommands.Add(apps);
    }

    /// <summary>
    /// Adds <c>list</c>, <c>get</c>, <c>add</c>, <c>edit</c>, <c>remove</c> and the <c>sdk-keys</c>
    /// group, in this order (<c>AppsModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>apps</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
