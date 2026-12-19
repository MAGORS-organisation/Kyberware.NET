using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>The commands of <c>kyberware abuse</c>: reports, queue, decide, quarantine and release.</summary>
internal sealed partial class AbuseModule
{
    /// <summary>
    /// Adds <c>reports</c>, <c>queue</c>, <c>decide</c>, <c>quarantine</c> and <c>release</c> to
    /// <c>kyberware abuse</c>, in this order.
    /// </summary>
    /// <param name="group">The <c>abuse</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(AbuseReportsCommand.Create(services));
        group.Subcommands.Add(AbuseQueueCommand.Create(services));
        group.Subcommands.Add(AbuseDecideCommand.Create(services));
        group.Subcommands.Add(AbuseQuarantineCommand.Create(services));
        group.Subcommands.Add(AbuseReleaseCommand.Create(services));
    }
}
