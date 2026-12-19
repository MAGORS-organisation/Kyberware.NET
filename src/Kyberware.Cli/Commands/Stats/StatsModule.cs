using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>
/// <c>kyberware stats</c>: the clicks, installs and conversions of the workspace over a period.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>StatsModule.Commands.cs</c>), so the tree is wired without editing this file. They are added in
/// help order: summary, breakdown, funnel, quality, export. Without that file the group has no
/// subcommands.
/// </remarks>
internal sealed partial class StatsModule : ICommandModule
{
    /// <summary>The description of <c>kyberware stats</c> in help.</summary>
    internal const string Description = "Show the clicks, installs and conversions of the workspace.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command stats = new("stats", Description);
        AddCommands(stats, services);
        root.Subcommands.Add(stats);
    }

    /// <summary>
    /// Adds <c>summary</c>, <c>breakdown</c>, <c>funnel</c>, <c>quality</c> and <c>export</c>, in this
    /// order (<c>StatsModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>stats</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
