using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Privacy;

/// <summary>The commands of <c>kyberware privacy</c>: erase.</summary>
internal sealed partial class PrivacyModule
{
    /// <summary>Adds <c>erase</c> to <c>kyberware privacy</c>.</summary>
    /// <param name="group">The <c>privacy</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(PrivacyEraseCommand.Create(services));
    }
}
