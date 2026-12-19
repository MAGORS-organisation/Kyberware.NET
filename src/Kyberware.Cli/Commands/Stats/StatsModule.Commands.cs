using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>The commands of <c>kyberware stats</c>: summary, breakdown, funnel, quality and export.</summary>
internal sealed partial class StatsModule
{
    /// <summary>
    /// Adds <c>summary</c>, <c>breakdown</c>, <c>funnel</c>, <c>quality</c> and <c>export</c> to
    /// <c>kyberware stats</c>, in this order.
    /// </summary>
    /// <param name="group">The <c>stats</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(StatsSummaryCommand.Create(services));
        group.Subcommands.Add(StatsBreakdownCommand.Create(services));
        group.Subcommands.Add(StatsFunnelCommand.Create(services));
        group.Subcommands.Add(StatsQualityCommand.Create(services));
        group.Subcommands.Add(StatsExportCommand.Create(services));
    }
}
