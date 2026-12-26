using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Webhooks.Deliveries;

public sealed class DeliveryReplayCommandTests
{
    private const string FailedId = "0193a7d0-7a8b-7c93-ae4f-8a0ba4b5c6d7";

    private const string WaitingId = "0193a7d0-8b9c-7da4-bf50-9b1cc6d7e8f9";

    private const string UnlistedId = "0193a7d0-0f1e-7a2b-8c3d-4e5f6a7b8c9d";

    private const string RemovedHint =
        "  Replays reach only active webhooks; add the address again with `kyberware webhooks add <url> --event <event>` for new events.";

    private static readonly string GivenUpPath = WebhookFixtures.ReplayPath(WebhookFixtures.GivenUpId);

    [Fact]
    public async Task A_given_up_delivery_named_by_its_short_id_is_queued_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        cli.AnswerSequence(HttpMethod.Post, GivenUpPath, () => WebhookFixtures.ReplayResponse(WebhookFixtures.GivenUpId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Delivery 9f3a4b06 queued again: link.quarantined to hooks.example.com/kyberware.",
                "· Check how it went with `kyberware webhooks deliveries list --webhook 1c4b7a90`.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.Equal(
            [
                "GET " + WebhookFixtures.DeliveriesPath + "?limit=200",
                "GET " + WebhookFixtures.WebhooksPath + "?include_deleted=true&limit=200",
                "POST " + GivenUpPath,
            ],
            cli.Requests.Select(request => request.Method.Method + " " + request.Uri.PathAndQuery).ToArray());
        CapturedRequest post = cli.Requests[2];
        Assert.Null(post.Body);
        WebhookFixtures.AssertFreshKey(post);
        Assert.False(cli.Requests[0].Headers.ContainsKey("Idempotency-Key"));
        Assert.False(cli.Requests[1].Headers.ContainsKey("Idempotency-Key"));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData(WebhookFixtures.RetryingId, "8d2e3f95", "attribution.created")]
    [InlineData(WebhookFixtures.GivenUpId, "9f3a4b06", "link.quarantined")]
    [InlineData(FailedId, "a4b5c6d7", "attribution.created")]
    public async Task Retrying_given_up_and_failed_deliveries_are_sent_again(string id, string shortId, string eventType)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        string path = WebhookFixtures.ReplayPath(id);
        cli.AnswerSequence(HttpMethod.Post, path, () => WebhookFixtures.ReplayResponse(id));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", id);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "✓ Delivery " + shortId + " queued again: " + eventType + " to hooks.example.com/kyberware.",
            cli.StdoutLines[0]);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, path));
        WebhookFixtures.AssertFreshKey(post);
    }

    [Fact]
    public async Task An_unlisted_whole_id_goes_to_the_server_without_checks()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        string path = WebhookFixtures.ReplayPath(UnlistedId);
        cli.AnswerSequence(HttpMethod.Post, path, () => WebhookFixtures.ReplayResponse(UnlistedId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", UnlistedId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Delivery 6a7b8c9d queued again.",
                "· Check how it went with `kyberware webhooks deliveries list`.",
            ],
            cli.StdoutLines);
        WebhookFixtures.AssertFreshKey(Assert.Single(cli.RequestsTo(HttpMethod.Post, path)));
    }

    [Fact]
    public async Task A_delivered_delivery_needs_no_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.DeliveredShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Delivery 7a1c2d84 was already delivered, so there is nothing to send again."], cli.StdoutLines);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_waiting_delivery_needs_no_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WaitingId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Delivery c6d7e8f9 has not failed; it waits for its next attempt."], cli.StdoutLines);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Theory]
    [InlineData(WebhookFixtures.DeliveredId, "· Delivery 7a1c2d84 was already delivered, so there is nothing to send again.")]
    [InlineData(WaitingId, "· Delivery c6d7e8f9 has not failed; it waits for its next attempt.")]
    public async Task Json_of_a_replay_that_needed_no_request_sends_nothing_again(string id, string info)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", id, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(0, result["replayed_count"]!.GetValue<int>());
        Assert.Empty(result["delivery_ids"]!.AsArray());
        Assert.Equal([info], cli.StderrLines);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_delivery_of_a_removed_webhook_cannot_be_sent_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.GivenUp(subscriptionId: WebhookFixtures.RemovedId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ Delivery 9f3a4b06 belongs to webhook 5e2a9b13 (hooks.example.com/kyberware), which was removed, so it cannot be sent again.",
                RemovedHint,
            ],
            cli.StderrLines);
        WebhookFixtures.AssertOnlyReads(cli);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_delivery_of_a_webhook_the_list_does_not_hold_cannot_be_sent_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.GivenUp(subscriptionId: WebhookFixtures.OtherId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpId);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ Delivery 9f3a4b06 belongs to webhook 6f3b0c24, which was removed, so it cannot be sent again.",
                RemovedHint,
            ],
            cli.StderrLines);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_delivery_the_server_does_not_know_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            WebhookFixtures.ReplayPath(UnlistedId),
            _ => CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found", "No such webhook delivery."));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", UnlistedId);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ There is no delivery with the id " + UnlistedId + " in this workspace.",
                "  `kyberware webhooks deliveries list` shows the newest deliveries.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_conflict_says_what_it_means_without_the_server_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            GivenUpPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.Conflict,
                "write-conflict",
                "The delivery cannot be replayed because its subscription is inactive or it was already accepted."));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ Delivery 9f3a4b06 cannot be sent again: it was delivered meanwhile, or its webhook was removed.",
                "  `kyberware webhooks deliveries list --all` shows its state.",
            ],
            cli.StderrLines);
        Assert.DoesNotContain("subscription", cli.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Json_is_the_answer_of_the_server()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        cli.AnswerSequence(HttpMethod.Post, GivenUpPath, () => WebhookFixtures.ReplayResponse(WebhookFixtures.GivenUpId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(1, result["replayed_count"]!.GetValue<int>());
        Assert.Equal(WebhookFixtures.GivenUpId, Assert.Single(result["delivery_ids"]!.AsArray())!.GetValue<string>());
        Assert.Equal("✓ Delivery 9f3a4b06 queued again: link.quarantined to hooks.example.com/kyberware.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task Yaml_is_the_answer_of_the_server()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        cli.AnswerSequence(HttpMethod.Post, GivenUpPath, () => WebhookFixtures.ReplayResponse(WebhookFixtures.GivenUpId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort, "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("replayed_count: 1", cli.StdoutLines);
        Assert.Contains(WebhookFixtures.GivenUpId, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_ids_joined()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        cli.AnswerSequence(HttpMethod.Post, GivenUpPath, () => WebhookFixtures.ReplayResponse(WebhookFixtures.GivenUpId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["replayed_count,delivery_ids", "1," + WebhookFixtures.GivenUpId], cli.StdoutLines);
    }

    [Fact]
    public async Task A_503_is_not_retried_without_server_idempotency()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        cli.AnswerSequence(
            HttpMethod.Post,
            GivenUpPath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.ServiceUnavailable),
            () => WebhookFixtures.ReplayResponse(WebhookFixtures.GivenUpId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.ServerError, exit);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, GivenUpPath);
        Assert.Single(posts);
        Assert.False(string.IsNullOrEmpty(WebhookFixtures.KeyOf(posts[0])));
    }

    [Fact]
    public async Task A_key_that_may_not_replay_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerListed(cli);
        WebhookFixtures.Forbid(cli, HttpMethod.Post, GivenUpPath);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort, "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError, "POST " + GivenUpPath);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_deliveries_gets_the_change_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.DeliveriesPath);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_webhooks_gets_the_change_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.GivenUp());
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.WebhooksPath);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay", WebhookFixtures.GivenUpShort);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    /// <summary>
    /// Answers the two lookups: the active webhook, and its deliveries in every state (delivered, retrying, given
    /// up, the literal <c>failed</c> and waiting).
    /// </summary>
    private static void AnswerListed(CliHarness cli)
    {
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(
            cli,
            WebhookFixtures.Delivered(),
            WebhookFixtures.Retrying(),
            WebhookFixtures.GivenUp(),
            WebhookFixtures.DeliveryObject(FailedId, status: "failed", lastError: "Refused."),
            WebhookFixtures.Waiting(WaitingId));
    }
}
