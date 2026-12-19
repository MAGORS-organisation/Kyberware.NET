using Kyberware.Cli.Commands.Webhooks.Deliveries;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Webhooks.Deliveries;

public sealed class DeliveryStatusFiltersTests
{
    private const string Error = "The endpoint answered 503 Service Unavailable.";

    [Fact]
    public void The_names_are_the_words_of_the_table()
    {
        Assert.Equal(["failed", "given-up", "retrying", "waiting", "delivered"], DeliveryStatusFilters.Names);
    }

    [Theory]
    [InlineData("failed", "Failed")]
    [InlineData("given-up", "GivenUp")]
    [InlineData(" Given-Up ", "GivenUp")]
    [InlineData("dead", "GivenUp")]
    [InlineData("retrying", "Retrying")]
    [InlineData("waiting", "Waiting")]
    [InlineData("pending", "Pending")]
    [InlineData("PENDING", "Pending")]
    [InlineData("delivered", "Delivered")]
    public void Every_word_and_wire_alias_is_read(string text, string filter)
    {
        Assert.Equal(Enum.Parse<DeliveryStatusFilter>(filter), DeliveryStatusFilters.Parse(text));
    }

    [Fact]
    public void An_unknown_status_names_the_words()
    {
        CliException ex = Assert.Throws<CliException>(() => DeliveryStatusFilters.Parse("broken"));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("\"broken\" is not a known status. Use one of: failed, given-up, retrying, waiting, delivered.", ex.Message);
    }

    [Theory]
    [InlineData("Delivered", "delivered", null, true)]
    [InlineData("Delivered", "pending", null, false)]
    [InlineData("GivenUp", "dead", Error, true)]
    [InlineData("GivenUp", " DEAD ", null, true)]
    [InlineData("GivenUp", "failed", Error, false)]
    [InlineData("Retrying", "pending", Error, true)]
    [InlineData("Retrying", "pending", null, false)]
    [InlineData("Waiting", "pending", null, true)]
    [InlineData("Waiting", "Pending", "", true)]
    [InlineData("Waiting", "pending", Error, false)]
    [InlineData("Pending", "pending", Error, true)]
    [InlineData("Pending", "pending", null, true)]
    [InlineData("Pending", "dead", null, false)]
    [InlineData("Failed", "dead", null, true)]
    [InlineData("Failed", "failed", null, true)]
    [InlineData("Failed", "pending", Error, true)]
    [InlineData("Failed", "pending", null, false)]
    [InlineData("Failed", "delivered", null, false)]
    [InlineData("Failed", "paused", Error, false)]
    public void Each_filter_matches_its_states(string filter, string status, string? lastError, bool matches)
    {
        WebhookDeliveryResponse delivery = new()
        {
            Id = Guid.Parse(WebhookFixtures.RetryingId),
            SubscriptionId = Guid.Parse(WebhookFixtures.ActiveId),
            EventType = "attribution.created",
            Status = status,
            Attempt = 1,
            LastError = lastError,
            CreatedAt = new DateTimeOffset(2026, 12, 5, 21, 12, 0, TimeSpan.Zero),
        };

        Assert.Equal(matches, DeliveryStatusFilters.Matches(Enum.Parse<DeliveryStatusFilter>(filter), delivery));
    }
}
