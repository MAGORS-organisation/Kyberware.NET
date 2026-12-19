using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Watch;

/// <summary>The options and the action of <c>kyberware watch</c> (<see cref="WatchCommand"/>).</summary>
internal sealed partial class WatchModule
{
    /// <summary>Sets the options and the action of <c>watch</c>, which has no subcommands and no arguments.</summary>
    /// <param name="command">The <c>watch</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services)
    {
        WatchCommand.Configure(command, services);
    }
}
