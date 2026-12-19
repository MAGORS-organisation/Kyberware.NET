using System.Globalization;
using System.Text.Json.Nodes;

using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Overview;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Webhooks;

public sealed class DeliveryStateTests
{
    private const string Error = "The endpoint did not answer within 10 seconds.";

    [Fact]
    public void The_statuses_are_the_wire_values()
    {
        Assert.Equal("pending", DeliveryState.Pending);
        Assert.Equal("delivered", DeliveryState.Delivered);
        Assert.Equal("failed", DeliveryState.Failed);
        Assert.Equal("dead", DeliveryState.Dead);
    }

    [Theory]
    [InlineData("delivered", null, "delivered")]
    [InlineData("pending", Error, "retrying")]
    [InlineData("pending", null, "waiting")]
    [InlineData("pending", "", "waiting")]
    [InlineData("failed", null, "failed")]
    [InlineData("dead", Error, "given up")]
    [InlineData("dead", null, "given up")]
    public void Every_status_has_its_word(string status, string? lastError, string word)
    {
        Assert.Equal(word, DeliveryState.Word(Delivery(status, lastError)));
    }

    [Theory]
    [InlineData(" DEAD ", null, "given up")]
    [InlineData("Dead", null, "given up")]
    [InlineData("Pending", null, "waiting")]
    [InlineData(" PENDING", Error, "retrying")]
    [InlineData("Delivered ", null, "delivered")]
    [InlineData("FAILED", null, "failed")]
    public void A_status_is_compared_trimmed_and_ignoring_case(string status, string? lastError, string word)
    {
        Assert.Equal(word, DeliveryState.Word(Delivery(status, lastError)));
    }

    [Fact]
    public void An_unknown_status_is_shown_as_sent_with_hidden_characters_made_visible()
    {
        Assert.Equal("paused", DeliveryState.Word(Delivery("paused")));
        Assert.Equal("on�hold�", DeliveryState.Word(Delivery("on\u001bhold‮")));
    }

    [Theory]
    [InlineData("dead", null, true)]
    [InlineData(" DEAD ", null, true)]
    [InlineData("Dead", Error, true)]
    [InlineData("failed", Error, false)]
    [InlineData("pending", Error, false)]
    [InlineData("delivered", null, false)]
    public void Given_up_means_dead(string status, string? lastError, bool givenUp)
    {
        Assert.Equal(givenUp, DeliveryState.IsGivenUp(Delivery(status, lastError)));
    }

    [Theory]
    [InlineData("pending", Error, true)]
    [InlineData("Pending", Error, true)]
    [InlineData(" PENDING ", Error, true)]
    [InlineData("pending", null, false)]
    [InlineData("pending", "", false)]
    [InlineData("dead", Error, false)]
    [InlineData("failed", Error, false)]
    public void Retrying_means_pending_with_an_error(string status, string? lastError, bool retrying)
    {
        Assert.Equal(retrying, DeliveryState.IsRetrying(Delivery(status, lastError)));
    }

    [Fact]
    public void The_given_up_deliveries_are_the_ones_kyberware_status_counts()
    {
        JsonObject[] deliveries =
        [
            WorkspaceFixtures.DeliveryObject(1, status: " DEAD ", lastError: Error),
            WorkspaceFixtures.DeliveryObject(2, status: "Dead"),
            WorkspaceFixtures.DeliveryObject(3, status: "dead", lastError: Error),
            WorkspaceFixtures.DeliveryObject(4, status: "Pending", lastError: Error),
            WorkspaceFixtures.DeliveryObject(5, status: "failed", lastError: Error),
            WorkspaceFixtures.DeliveryObject(6),
        ];

        StatusItem item = HealthChecks.WebhooksItem(
            OverviewTestData.WebhookList(WorkspaceFixtures.WebhookObject()),
            OverviewTestData.DeliveryList(deliveries));
        int givenUp = deliveries.Select(WorkspaceFixtures.Read<WebhookDeliveryResponse>).Count(DeliveryState.IsGivenUp);

        Assert.Equal(3, givenUp);
        Assert.StartsWith(
            string.Create(CultureInfo.InvariantCulture, $"{givenUp} deliveries were given up"),
            item.Summary,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_retrying_deliveries_are_the_ones_kyberware_status_counts()
    {
        JsonObject[] deliveries =
        [
            WorkspaceFixtures.DeliveryObject(1, status: "Pending", lastError: Error),
            WorkspaceFixtures.DeliveryObject(2, status: " pending ", lastError: Error),
            WorkspaceFixtures.DeliveryObject(3, status: "PENDING"),
            WorkspaceFixtures.DeliveryObject(4, status: "failed", lastError: Error),
            WorkspaceFixtures.DeliveryObject(5),
        ];

        StatusItem item = HealthChecks.WebhooksItem(
            OverviewTestData.WebhookList(WorkspaceFixtures.WebhookObject()),
            OverviewTestData.DeliveryList(deliveries));
        WebhookDeliveryResponse[] read = [.. deliveries.Select(WorkspaceFixtures.Read<WebhookDeliveryResponse>)];
        int retrying = read.Count(DeliveryState.IsRetrying);

        Assert.Equal(2, retrying);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"{retrying} deliveries failed and will be retried"),
            item.Summary);
        Assert.Equal(["retrying", "retrying", "waiting", "failed", "delivered"], read.Select(DeliveryState.Word).ToArray());
    }

    /// <summary>A delivery of the fixture webhook with a status and an optional error.</summary>
    private static WebhookDeliveryResponse Delivery(string status, string? lastError = null) =>
        new()
        {
            Id = Guid.Parse("0193a7c2-4b1e-7c3d-9a2f-3e5f7a1c2d84"),
            SubscriptionId = Guid.Parse(WorkspaceFixtures.WebhookId),
            EventType = "attribution.created",
            Status = status,
            Attempt = 1,
            LastError = lastError,
            CreatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        };
}
