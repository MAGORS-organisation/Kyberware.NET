using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Status;

/// <summary>
/// <c>kyberware status</c>: the server and the workspace the profile is signed in to, what is left to
/// set up and what needs attention.
/// </summary>
/// <remarks>
/// The options and the action are set by <c>Configure</c>, which lives in a file of its own
/// (<c>StatusModule.Command.cs</c>), so the tree is wired without editing this file. Without that file
/// the command does nothing.
/// </remarks>
internal sealed partial class StatusModule : ICommandModule
{
    /// <summary>The description of <c>kyberware status</c> in help.</summary>
    internal const string Description =
        "Check the server and the workspace you are signed in to: what is left to set up and what needs attention.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command status = new("status", Description);
        Configure(status, services);
        root.Subcommands.Add(status);
    }

    /// <summary>Sets the options and the action of <c>status</c> (<c>StatusModule.Command.cs</c>).</summary>
    /// <param name="command">The <c>status</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services);
}
