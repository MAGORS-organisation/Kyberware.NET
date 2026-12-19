using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Completion;

/// <summary>
/// <c>kyberware completion</c>: prints the script that completes <c>kyberware</c> commands in a shell.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>CompletionModule.Commands.cs</c>), so the tree is wired without editing this file. They are
/// added in help order: powershell, bash, zsh, fish. The module is registered last, so the root it is
/// given already holds every other command when <c>AddCommands</c> runs. Without that file the group
/// has no subcommands.
/// </remarks>
internal sealed partial class CompletionModule : ICommandModule
{
    /// <summary>The description of <c>kyberware completion</c> in help.</summary>
    internal const string Description = "Print the script that completes kyberware commands in your shell.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command completion = new("completion", Description);
        AddCommands(completion, root, services);
        root.Subcommands.Add(completion);
    }

    /// <summary>
    /// Adds <c>powershell</c>, <c>bash</c>, <c>zsh</c> and <c>fish</c>, in this order, and whatever the
    /// completion needs on the finished tree (<c>CompletionModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>completion</c> command.</param>
    /// <param name="root">The root command, which already holds every other command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, RootCommand root, CliServices services);
}
