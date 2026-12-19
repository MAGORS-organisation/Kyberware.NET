using Kyberware.Cli.Webhooks;

namespace Kyberware.Cli.Tests.Webhooks;

public sealed class WebhookApiTests
{
    private static readonly Guid WebhookId = Guid.Parse("0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90");

    private static readonly Guid DeliveryId = Guid.Parse("0193a7c2-4b1e-7c3d-9a2f-3e5f7a1c2d84");

    [Fact]
    public void The_paths_are_those_of_the_webhook_endpoints()
    {
        Assert.Equal("/api/v1/webhooks", WebhookApi.Webhooks);
        Assert.Equal("/api/v1/webhooks/deliveries", WebhookApi.Deliveries);
        Assert.Equal("/api/v1/webhooks/deliveries/replay-dead", WebhookApi.ReplayDead);
        Assert.Equal("/api/v1/webhooks/0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90", WebhookApi.Webhook(WebhookId));
        Assert.Equal("/api/v1/webhooks/0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90/test", WebhookApi.Test(WebhookId));
        Assert.Equal("/api/v1/webhooks/deliveries/0193a7c2-4b1e-7c3d-9a2f-3e5f7a1c2d84/replay", WebhookApi.Replay(DeliveryId));
    }

    [Fact]
    public void The_query_names_are_the_camel_case_names_of_the_server()
    {
        Assert.Equal("onlyActive", WebhookApi.OnlyActive);
        Assert.Equal("subscriptionId", WebhookApi.SubscriptionId);
        Assert.Equal("includePayload", WebhookApi.IncludePayload);
        Assert.Equal("limit", WebhookApi.Limit);
        Assert.Equal(100, WebhookApi.MaxDeliveries);
    }

    [Fact]
    public void The_status_overview_reads_the_same_paths()
    {
        Assert.Equal(Kyberware.Cli.Overview.OverviewApi.Webhooks, WebhookApi.Webhooks);
        Assert.Equal(Kyberware.Cli.Overview.OverviewApi.Deliveries, WebhookApi.Deliveries);
    }
}
