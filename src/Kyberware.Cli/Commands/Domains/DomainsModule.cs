using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains</c>: the domains of the workspace's short links, their DNS ownership check
/// and their app association files.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>DomainsModule.Commands.cs</c>), so the tree is wired without editing this file. They are added
/// in help order: list, get, add, edit, remove, verify, history. Without that file the group has no
/// subcommands.
/// </remarks>
internal sealed partial class DomainsModule : ICommandModule
{
    /// <summary>The description of <c>kyberware domains</c> in help.</summary>
    internal const string Description = "Manage the domains of your short links, their DNS check and app association files.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command domains = new("domains", Description);
        AddCommands(domains, services);
        root.Subcommands.Add(domains);
    }

    /// <summary>
    /// Adds <c>list</c>, <c>get</c>, <c>add</c>, <c>edit</c>, <c>remove</c>, <c>verify</c> and
    /// <c>history</c>, in this order (<c>DomainsModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>domains</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
