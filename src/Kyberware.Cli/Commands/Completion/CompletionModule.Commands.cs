using System.CommandLine;

using Kyberware.Cli.Completion;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Completion;

/// <summary>
/// The commands of <c>kyberware completion</c>: powershell, bash, zsh and fish; and what the completion needs on the
/// finished tree: the local values, the closed sets of parts 4 to 6 and the <c>[complete:v1]</c> directive.
/// </summary>
internal sealed partial class CompletionModule
{
    /// <summary>
    /// Adds <c>powershell</c>, <c>bash</c>, <c>zsh</c> and <c>fish</c> to <c>kyberware completion</c>, in this order;
    /// attaches the profile names and server addresses of <c>config.json</c> and the closed sets of parts 4 to 6 to their
    /// symbols; and adds the <c>[complete:v1]</c> directive the scripts call.
    /// </summary>
    /// <param name="group">The <c>completion</c> command.</param>
    /// <param name="root">The root command, which already holds every other command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, RootCommand root, CliServices services)
    {
        foreach (ShellScript shell in ShellScripts.All)
        {
            group.Subcommands.Add(CompletionScriptCommand.Create(shell, services));
        }

        LocalCompletionValues.Attach(root, services);
        LegacyCompletionValues.Attach(root, services.Options);
        root.Directives.Add(CompletionDirective.Create(services));
    }
}
