using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// <c>kyberware webhooks deliveries</c>: the deliveries of the webhooks and sending failed ones again. The group has
/// no action of its own.
/// </summary>
internal static class DeliveryCommands
{
    /// <summary>The description of the group in help.</summary>
    public const string Description = "Check the deliveries of your webhooks and send failed ones again.";

    /// <summary>Builds the group with <c>list</c>, <c>replay</c> and <c>replay-dead</c>, in this order.</summary>
    /// <param name="services">The services the commands run with.</param>
    /// <returns>The group.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Command deliveries = new("deliveries", Description);
        deliveries.Subcommands.Add(DeliveryListCommand.Create(services));
        deliveries.Subcommands.Add(DeliveryReplayCommand.Create(services));
        deliveries.Subcommands.Add(DeliveryReplayDeadCommand.Create(services));
        return deliveries;
    }
}
