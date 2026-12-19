using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// <c>kyberware abuse</c>: the abuse reports against the workspace's links, and the instance operator's
/// triage of every workspace's reports and quarantined links.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>AbuseModule.Commands.cs</c>), so the tree is wired without editing this file. They are added in
/// help order: reports, queue, decide, quarantine, release. Without that file the group has no
/// subcommands.
/// </remarks>
internal sealed partial class AbuseModule : ICommandModule
{
    /// <summary>The description of <c>kyberware abuse</c> in help.</summary>
    internal const string Description =
        "Read the abuse reports against your links. The instance operator also decides them and quarantines links.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command abuse = new("abuse", Description);
        AddCommands(abuse, services);
        root.Subcommands.Add(abuse);
    }

    /// <summary>
    /// Adds <c>reports</c>, <c>queue</c>, <c>decide</c>, <c>quarantine</c> and <c>release</c>, in this
    /// order (<c>AbuseModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>abuse</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
