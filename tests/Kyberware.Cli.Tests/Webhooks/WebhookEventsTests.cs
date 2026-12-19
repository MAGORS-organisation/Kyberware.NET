using Kyberware.Cli.Webhooks;

namespace Kyberware.Cli.Tests.Webhooks;

public sealed class WebhookEventsTests
{
    [Fact]
    public void Every_event_of_the_server_is_listed_in_its_order()
    {
        // The order and spelling of WebhookEventTypes.All in the control plane (api-config §4.8).
        string[] expected =
        [
            "attribution.created",
            "link.created",
            "link.updated",
            "link.quarantined",
            "link.released",
            "domain.verification_failed",
            "webhook.test",
        ];

        Assert.Equal(expected, WebhookEvents.All.ToArray());
    }

    [Theory]
    [InlineData("attribution.created")]
    [InlineData("link.quarantined")]
    [InlineData("domain.verification_failed")]
    [InlineData("webhook.test")]
    public void A_listed_name_is_known(string name)
    {
        Assert.True(WebhookEvents.IsKnown(name));
    }

    [Theory]
    [InlineData("Attribution.Created")]
    [InlineData("LINK.CREATED")]
    [InlineData(" link.created")]
    [InlineData("link.created ")]
    [InlineData("link.deleted")]
    [InlineData("")]
    public void Names_are_compared_ordinal_as_the_server_does(string name)
    {
        Assert.False(WebhookEvents.IsKnown(name));
    }
}
