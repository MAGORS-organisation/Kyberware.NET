using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Privacy;

/// <summary>
/// <c>kyberware privacy</c>: data protection requests about the people who installed the workspace's
/// apps.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>PrivacyModule.Commands.cs</c>), so the tree is wired without editing this file. It adds
/// <c>erase</c>. Without that file the group has no subcommands.
/// </remarks>
internal sealed partial class PrivacyModule : ICommandModule
{
    /// <summary>The description of <c>kyberware privacy</c> in help.</summary>
    internal const string Description = "Handle data protection requests about the people who installed your apps.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command privacy = new("privacy", Description);
        AddCommands(privacy, services);
        root.Subcommands.Add(privacy);
    }

    /// <summary>Adds <c>erase</c> (<c>PrivacyModule.Commands.cs</c>).</summary>
    /// <param name="group">The <c>privacy</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
