using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Export;

/// <summary>
/// <c>kyberware export</c>: downloads the workspace's settings, links, installs, attributions, abuse
/// reports and audit log as one ZIP file.
/// </summary>
/// <remarks>
/// The options and the action are set by <c>Configure</c>, which lives in a file of its own
/// (<c>ExportModule.Command.cs</c>), so the tree is wired without editing this file. Without that file
/// the command does nothing.
/// </remarks>
internal sealed partial class ExportModule : ICommandModule
{
    /// <summary>The description of <c>kyberware export</c> in help.</summary>
    internal const string Description =
        "Download the workspace's settings, links, installs, attributions, abuse reports and audit log as one ZIP file.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command export = new("export", Description);
        Configure(export, services);
        root.Subcommands.Add(export);
    }

    /// <summary>Sets the options and the action of <c>export</c> (<c>ExportModule.Command.cs</c>).</summary>
    /// <param name="command">The <c>export</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services);
}
