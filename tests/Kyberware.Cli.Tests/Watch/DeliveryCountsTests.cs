using Kyberware.Cli.Watch;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Watch;

public sealed class DeliveryCountsTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);

    private static readonly HashSet<Guid> Active = [WatchTestData.WebhookId];

    [Fact]
    public void Each_state_is_counted_by_its_word()
    {
        WebhookDeliveryResponse[] deliveries =
        [
            WatchTestData.Delivery(1, "delivered", At, code: 200),
            WatchTestData.Delivery(2, "delivered", At, code: 204),
            WatchTestData.Delivery(3, "pending", At, lastError: "The endpoint answered with HTTP status 503.", code: 503),
            WatchTestData.Delivery(4, "pending", At),
            WatchTestData.Delivery(5, "failed", At, lastError: "refused"),
            WatchTestData.Delivery(6, "dead", At, lastError: "refused"),
        ];

        DeliveryCounts counts = DeliveryCounts.Of(deliveries, Active);

        Assert.Equal(new DeliveryCounts(Read: 6, Delivered: 2, Retrying: 1, Waiting: 1, Failed: 1, GivenUp: 1), counts);
    }

    [Fact]
    public void Statuses_are_compared_trimmed_and_ignoring_case()
    {
        WebhookDeliveryResponse[] deliveries =
        [
            WatchTestData.Delivery(1, " DEAD ", At),
            WatchTestData.Delivery(2, "Pending", At),
            WatchTestData.Delivery(3, "Delivered", At),
        ];

        DeliveryCounts counts = DeliveryCounts.Of(deliveries, Active);

        Assert.Equal(new DeliveryCounts(Read: 3, Delivered: 1, Retrying: 0, Waiting: 1, Failed: 0, GivenUp: 1), counts);
    }

    [Fact]
    public void An_unknown_status_is_read_but_not_counted()
    {
        DeliveryCounts counts = DeliveryCounts.Of([WatchTestData.Delivery(1, "queued", At)], Active);

        Assert.Equal(new DeliveryCounts(Read: 1, Delivered: 0, Retrying: 0, Waiting: 0, Failed: 0, GivenUp: 0), counts);
    }

    [Fact]
    public void Deliveries_of_switched_off_and_unknown_webhooks_are_not_counted()
    {
        WebhookDeliveryResponse[] deliveries =
        [
            WatchTestData.Delivery(1, "dead", At, webhook: WatchTestData.OtherWebhookId),
            WatchTestData.Delivery(2, "dead", At, webhook: WatchTestData.UnknownWebhookId),
            WatchTestData.Delivery(3, "delivered", At),
        ];

        DeliveryCounts counts = DeliveryCounts.Of(deliveries, Active);

        Assert.Equal(new DeliveryCounts(Read: 3, Delivered: 1, Retrying: 0, Waiting: 0, Failed: 0, GivenUp: 0), counts);
    }

    [Fact]
    public void Nothing_returned_counts_nothing()
    {
        Assert.Equal(new DeliveryCounts(0, 0, 0, 0, 0, 0), DeliveryCounts.Of([], Active));
    }
}
