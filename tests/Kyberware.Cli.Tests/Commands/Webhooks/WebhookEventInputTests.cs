using Kyberware.Cli.Commands.Webhooks;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookEventInputTests
{
    private const string EventList =
        "attribution.created, link.created, link.updated, link.quarantined, link.released, domain.verification_failed, webhook.test";

    [Fact]
    public void Events_are_read_from_repeated_values_and_comma_lists_in_order()
    {
        IReadOnlyList<string> events = WebhookEventInput.Parse(["attribution.created,link.quarantined", " link.released "]);

        Assert.Equal(["attribution.created", "link.quarantined", "link.released"], events);
    }

    [Fact]
    public void Events_are_accepted_ignoring_case_and_sent_in_the_canonical_spelling()
    {
        IReadOnlyList<string> events = WebhookEventInput.Parse(["Attribution.Created", "DOMAIN.VERIFICATION_FAILED"]);

        Assert.Equal(["attribution.created", "domain.verification_failed"], events);
    }

    [Fact]
    public void Duplicates_are_dropped_and_the_first_place_is_kept()
    {
        IReadOnlyList<string> events = WebhookEventInput.Parse(["link.quarantined,attribution.created", "LINK.QUARANTINED"]);

        Assert.Equal(["link.quarantined", "attribution.created"], events);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ,")]
    public void No_event_asks_for_one(string? value)
    {
        string[]? values = value is null ? null : new[] { value };

        CliException ex = Assert.Throws<CliException>(() => WebhookEventInput.Parse(values));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("Choose the events with --event, for example --event attribution.created.", ex.Message);
        Assert.Equal("Events: " + EventList + ". Repeat --event or separate events with commas.", ex.Hint);
    }

    [Fact]
    public void An_unknown_event_names_the_set()
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookEventInput.Parse(["attribution.created,link.deleted"]));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("\"link.deleted\" is not a webhook event. Use one of: " + EventList + ".", ex.Message);
        Assert.Null(ex.Hint);
    }

    [Fact]
    public void Link_created_and_link_updated_are_ordinary_events()
    {
        Assert.Equal(["link.created", "link.updated"], WebhookEventInput.Parse(["link.created,link.updated"]));
        Assert.Equal("webhook.test", WebhookEventInput.TestEvent);
    }
}
