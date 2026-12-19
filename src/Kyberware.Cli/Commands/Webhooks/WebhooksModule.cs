using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// <c>kyberware webhooks</c>: the webhooks that send the workspace's events to the user's own HTTPS
/// endpoints, and their deliveries.
/// </summary>
/// <remarks>
/// The subcommands are added by <c>AddCommands</c>, which lives in a file of its own
/// (<c>WebhooksModule.Commands.cs</c>), so the tree is wired without editing this file. They are added
/// in help order: list, add, remove, test, deliveries. Without that file the group has no subcommands.
/// </remarks>
internal sealed partial class WebhooksModule : ICommandModule
{
    /// <summary>The description of <c>kyberware webhooks</c> in help.</summary>
    internal const string Description =
        "Send the events of your workspace to your own HTTPS endpoints, and check their deliveries.";

    /// <inheritdoc/>
    public void Register(RootCommand root, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);

        Command webhooks = new("webhooks", Description);
        AddCommands(webhooks, services);
        root.Subcommands.Add(webhooks);
    }

    /// <summary>
    /// Adds <c>list</c>, <c>add</c>, <c>remove</c>, <c>test</c> and the <c>deliveries</c> group, in this
    /// order (<c>WebhooksModule.Commands.cs</c>).
    /// </summary>
    /// <param name="group">The <c>webhooks</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services);
}
