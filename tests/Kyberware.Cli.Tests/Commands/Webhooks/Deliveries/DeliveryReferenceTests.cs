using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Webhooks.Deliveries;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Webhooks.Deliveries;

public sealed class DeliveryReferenceTests
{
    [Fact]
    public void A_whole_id_and_a_short_form_are_recognized()
    {
        DeliveryReference whole = DeliveryReference.Parse(" " + WebhookFixtures.RetryingId + " ");
        DeliveryReference shortForm = DeliveryReference.Parse("8D2E3F95");

        Assert.False(whole.IsShort);
        Assert.Equal(Guid.Parse(WebhookFixtures.RetryingId), whole.Id);
        Assert.Equal(WebhookFixtures.RetryingId, whole.Text);
        Assert.True(shortForm.IsShort);
        Assert.Null(shortForm.Id);
        Assert.Equal("8D2E3F95", shortForm.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_reference_asks_for_an_id(string? text)
    {
        CliException ex = Assert.Throws<CliException>(() => DeliveryReference.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("Name the delivery by its id or the last 8 characters of its id.", ex.Message);
    }

    [Fact]
    public void Too_few_hex_digits_ask_for_the_last_8()
    {
        CliException ex = Assert.Throws<CliException>(() => DeliveryReference.Parse("8d2e3f9"));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("Name the delivery by its id or at least the last 8 characters of it.", ex.Message);
    }

    [Theory]
    [InlineData("hooks.example.com", "\"hooks.example.com\" is not a delivery id.")]
    [InlineData(CliHarness.ApiKey, "\"[redacted]\" is not a delivery id.")]
    public void Anything_else_is_no_delivery_id(string text, string message)
    {
        CliException ex = Assert.Throws<CliException>(() => DeliveryReference.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal(message, ex.Message);
        Assert.Equal("`kyberware webhooks deliveries list` shows the ids.", ex.Hint);
    }

    [Fact]
    public async Task A_usage_error_needs_neither_a_profile_nor_a_request()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", "nope");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ \"nope\" is not a delivery id.", "  `kyberware webhooks deliveries list` shows the ids."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_listed_whole_id_is_found_with_its_delivery()
    {
        using CliHarness cli = new();
        DeliveryLookup lookup = await LookupAsync(cli, WebhookFixtures.Retrying());

        (Guid id, WebhookDeliveryResponse? listed) = await ResolveAsync(lookup, WebhookFixtures.RetryingId);

        Assert.Equal(Guid.Parse(WebhookFixtures.RetryingId), id);
        Assert.NotNull(listed);
    }

    [Fact]
    public async Task An_unlisted_whole_id_is_used_as_it_is()
    {
        using CliHarness cli = new();
        DeliveryLookup lookup = await LookupAsync(cli, WebhookFixtures.Retrying());

        (Guid id, WebhookDeliveryResponse? listed) = await ResolveAsync(lookup, WebhookFixtures.GivenUpId);

        Assert.Equal(Guid.Parse(WebhookFixtures.GivenUpId), id);
        Assert.Null(listed);
    }

    [Fact]
    public async Task A_short_form_matches_among_the_newest_1000()
    {
        using CliHarness cli = new();
        DeliveryLookup lookup = await LookupAsync(cli, [.. Newer(999), WebhookFixtures.GivenUp()]);

        (Guid id, WebhookDeliveryResponse? listed) = await ResolveAsync(lookup, WebhookFixtures.GivenUpShort);

        Assert.Equal(Guid.Parse(WebhookFixtures.GivenUpId), id);
        Assert.NotNull(listed);
        Assert.Equal(5, cli.Requests.Count);
        Assert.All(cli.Requests, request => Assert.Equal("200", WebhookFixtures.Query(request)["limit"]));
    }

    [Fact]
    public async Task A_short_form_without_any_delivery_is_not_found()
    {
        using CliHarness cli = new();
        DeliveryLookup lookup = await LookupAsync(cli);

        CliException ex = await FailAsync(lookup, WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("There are no webhook deliveries yet, so there is no delivery 9f3a4b06.", ex.Message);
        Assert.Equal("`kyberware webhooks deliveries list` shows them once events were sent.", ex.Hint);
    }

    [Fact]
    public async Task A_short_form_that_matches_none_of_the_newest_is_not_found()
    {
        using CliHarness cli = new();
        DeliveryLookup lookup = await LookupAsync(cli, WebhookFixtures.Retrying(), WebhookFixtures.Delivered());

        CliException ex = await FailAsync(lookup, WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("None of the newest 2 deliveries has an id that ends with 9f3a4b06.", ex.Message);
        Assert.Equal("`kyberware webhooks deliveries list --all --json` shows the whole ids.", ex.Hint);
    }

    [Fact]
    public async Task A_short_form_of_an_older_delivery_needs_its_whole_id()
    {
        using CliHarness cli = new();
        DeliveryLookup lookup = await LookupAsync(cli, [.. Newer(1000), WebhookFixtures.GivenUp()]);

        CliException ex = await FailAsync(lookup, WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("None of the newest 1,000 deliveries has an id that ends with 9f3a4b06.", ex.Message);
        Assert.Equal("Name it by its whole id: the CLI reads only the newest 1,000 deliveries.", ex.Hint);
    }

    [Fact]
    public async Task Two_deliveries_with_the_same_last_digits_are_listed_whole()
    {
        using CliHarness cli = new();
        const string SameTail = "0193a7d0-4d5e-7f60-b17c-1e2f8d2e3f95";
        DeliveryLookup lookup = await LookupAsync(cli, WebhookFixtures.Retrying(), WebhookFixtures.Delivered(SameTail));

        CliException ex = await FailAsync(lookup, WebhookFixtures.RetryingShort);

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal(
            "Several deliveries have ids that end with 8d2e3f95: " + WebhookFixtures.RetryingId + ", " + SameTail + ".",
            ex.Message);
        Assert.Equal("Name the delivery by its whole id.", ex.Hint);
    }

    private static IEnumerable<JsonObject> Newer(int count) =>
        Enumerable.Range(1, count).Select(number => WebhookFixtures.Delivered(WebhookFixtures.NumberedDeliveryId(number)));

    private static async Task<DeliveryLookup> LookupAsync(CliHarness cli, params JsonObject[] deliveries)
    {
        await cli.SeedSignedInAsync();
        cli.AnswerPages(WebhookFixtures.DeliveriesPath, deliveries);
        CliContext context = cli.CreateContext("webhooks", "deliveries", "list");
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        return new DeliveryLookup(context.CreateApiClient(profile), AccessDenied.ChangeWebhooks);
    }

    private static Task<(Guid Id, WebhookDeliveryResponse? Listed)> ResolveAsync(DeliveryLookup lookup, string text) =>
        lookup.ResolveAsync(DeliveryReference.Parse(text), TestContext.Current.CancellationToken);

    private static Task<CliException> FailAsync(DeliveryLookup lookup, string text) =>
        Assert.ThrowsAsync<CliException>(() => lookup.ResolveAsync(DeliveryReference.Parse(text), TestContext.Current.CancellationToken));
}
