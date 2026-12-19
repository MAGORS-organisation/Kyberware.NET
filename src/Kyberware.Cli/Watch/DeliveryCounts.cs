using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The webhook deliveries of the latest read, counted by state as <c>kyberware status</c> counts them: only the
/// deliveries of active webhooks, because only those can be replayed.
/// </summary>
/// <param name="Read">The deliveries the API returned, of every webhook (at most 100).</param>
/// <param name="Delivered">Deliveries of active webhooks the endpoint accepted.</param>
/// <param name="Retrying">Deliveries of active webhooks that failed and will be retried.</param>
/// <param name="Waiting">Deliveries of active webhooks that wait for their first attempt.</param>
/// <param name="Failed">Deliveries of active webhooks with the status <c>failed</c>.</param>
/// <param name="GivenUp">Deliveries of active webhooks that were given up.</param>
internal sealed record DeliveryCounts(int Read, int Delivered, int Retrying, int Waiting, int Failed, int GivenUp)
{
    /// <summary>Counts deliveries by the word of their state (<see cref="DeliveryState.Word"/>); other states are not counted.</summary>
    /// <param name="deliveries">The deliveries the API returned.</param>
    /// <param name="activeWebhooks">The ids of the active webhooks of the latest list.</param>
    /// <returns>The counts.</returns>
    public static DeliveryCounts Of(IReadOnlyList<WebhookDeliveryResponse> deliveries, IReadOnlySet<Guid> activeWebhooks)
    {
        ArgumentNullException.ThrowIfNull(deliveries);
        ArgumentNullException.ThrowIfNull(activeWebhooks);

        int delivered = 0;
        int retrying = 0;
        int waiting = 0;
        int failed = 0;
        int givenUp = 0;
        foreach (WebhookDeliveryResponse delivery in deliveries)
        {
            if (!activeWebhooks.Contains(delivery.SubscriptionId))
            {
                continue;
            }

            switch (DeliveryState.Word(delivery))
            {
                case WatchTexts.Delivered:
                    delivered++;
                    break;
                case WatchTexts.Retrying:
                    retrying++;
                    break;
                case WatchTexts.Waiting:
                    waiting++;
                    break;
                case WatchTexts.Failed:
                    failed++;
                    break;
                case WatchTexts.GivenUp:
                    givenUp++;
                    break;
                default:
                    break;
            }
        }

        return new DeliveryCounts(deliveries.Count, delivered, retrying, waiting, failed, givenUp);
    }
}
