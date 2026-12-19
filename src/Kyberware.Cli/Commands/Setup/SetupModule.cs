using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// <c>kyberware setup</c>: sets up the workspace step by step, asking at the terminal: domain, DNS
/// check, app, first link and SDK key.
/// </summary>
/// <remarks>
/// The options and the action are set by <c>Configure</c>, which lives in a file of its own
/// (<c>SetupModule.Command.cs</c>), so the tree is wired without editing this file. Without that file
/// the command does nothing.
/// </remarks>
internal sealed partial class SetupModule : ICommandModule
{
    /// <summary>The description of <c>kyberware setup</c> in help.</summary>
    internal const string Description = "Set up your workspace step by step: domain, DNS check, app, first link and SDK key.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command setup = new("setup", Description);
        Configure(setup, services);
        root.Subcommands.Add(setup);
    }

    /// <summary>Sets the options and the action of <c>setup</c> (<c>SetupModule.Command.cs</c>).</summary>
    /// <param name="command">The <c>setup</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services);
}
