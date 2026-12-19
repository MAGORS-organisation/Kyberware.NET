using System.CommandLine;

using Kyberware.Cli.Commands.Webhooks.Deliveries;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>The commands of <c>kyberware webhooks</c>: list, add, remove, test and the <c>deliveries</c> group.</summary>
internal sealed partial class WebhooksModule
{
    /// <summary>
    /// Adds <c>list</c>, <c>add</c>, <c>remove</c>, <c>test</c> and the <c>deliveries</c> group to
    /// <c>kyberware webhooks</c>, in this order.
    /// </summary>
    /// <param name="group">The <c>webhooks</c> command.</param>
    /// <param name="services">The services the commands run with.</param>
    static partial void AddCommands(Command group, CliServices services)
    {
        group.Subcommands.Add(WebhookListCommand.Create(services));
        group.Subcommands.Add(WebhookAddCommand.Create(services));
        group.Subcommands.Add(WebhookRemoveCommand.Create(services));
        group.Subcommands.Add(WebhookTestCommand.Create(services));
        group.Subcommands.Add(DeliveryCommands.Create(services));
    }
}
