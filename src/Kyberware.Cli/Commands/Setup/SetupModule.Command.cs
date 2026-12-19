using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>The action of <c>kyberware setup</c> (<see cref="SetupCommand"/>).</summary>
internal sealed partial class SetupModule
{
    /// <summary>Sets the action of <c>setup</c>, which takes no options of its own.</summary>
    /// <param name="command">The <c>setup</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    static partial void Configure(Command command, CliServices services)
    {
        SetupCommand.Configure(command, services);
    }
}
