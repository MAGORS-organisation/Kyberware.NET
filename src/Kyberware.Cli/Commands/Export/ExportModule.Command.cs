using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Export;

/// <summary>The options and the action of <c>kyberware export</c>.</summary>
internal sealed partial class ExportModule
{
    /// <summary>Adds <c>-o, --file</c>, <c>--force</c> and the action to <c>kyberware export</c> (<see cref="ExportCommand"/>).</summary>
    /// <param name="command">The <c>export</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services) => ExportCommand.Configure(command, services);
}
