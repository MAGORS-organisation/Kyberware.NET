using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Status;

/// <summary>The action of <c>kyberware status</c> (<see cref="StatusCommand"/>).</summary>
internal sealed partial class StatusModule
{
    /// <summary>Sets the action of <c>status</c>, which takes no options of its own.</summary>
    /// <param name="command">The <c>status</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services)
    {
        StatusCommand.Configure(command, services);
    }
}
