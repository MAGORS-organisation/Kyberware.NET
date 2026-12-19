using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// <c>kyberware keys</c>: the API keys of the workspace.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>KeysModule.Commands.cs</c>), so the tree is wired without editing this file. They are added in
/// help order: list, create, revoke. Without that file the group has no subcommands.
/// </remarks>
internal sealed partial class KeysModule : ICommandModule
{
    /// <summary>The description of <c>kyberware keys</c> in help.</summary>
    internal const string Description = "Manage the API keys of the workspace.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command keys = new("keys", Description);
        AddCommands(keys, services);
        root.Subcommands.Add(keys);
    }

    /// <summary>
    /// Adds <c>list</c>, <c>create</c> and <c>revoke</c>, in this order (<c>KeysModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>keys</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
