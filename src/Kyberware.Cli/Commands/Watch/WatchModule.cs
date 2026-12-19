using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Watch;

/// <summary>
/// <c>kyberware watch</c>: follows the clicks, installs, webhook deliveries and abuse reports of the
/// workspace live, until the user presses q.
/// </summary>
/// <remarks>
/// The options and the action are set by <c>Configure</c>, which lives in a file of its own
/// (<c>WatchModule.Command.cs</c>), so the tree is wired without editing this file. Without that file
/// the command does nothing.
/// </remarks>
internal sealed partial class WatchModule : ICommandModule
{
    /// <summary>The description of <c>kyberware watch</c> in help.</summary>
    internal const string Description =
        "Follow clicks, installs, webhook deliveries and abuse reports live until you press q.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command watch = new("watch", Description);
        Configure(watch, services);
        root.Subcommands.Add(watch);
    }

    /// <summary>Sets the options and the action of <c>watch</c> (<c>WatchModule.Command.cs</c>).</summary>
    /// <param name="command">The <c>watch</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services);
}
