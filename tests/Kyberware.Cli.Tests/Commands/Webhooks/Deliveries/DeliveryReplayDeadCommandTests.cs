using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Webhooks.Deliveries;

public sealed class DeliveryReplayDeadCommandTests
{
    private const string Path = WebhookFixtures.ReplayDeadPath;

    private const string CheckLine = "· Check how they went with `kyberware webhooks deliveries list`.";

    private const string MayRemain = "· More given-up deliveries may remain; run `kyberware webhooks deliveries replay-dead` again.";

    private const string Repeated =
        "! Some deliveries were given up again while this command ran, so it stopped: their endpoint still refuses them.";

    [Fact]
    public async Task Nothing_given_up_needs_one_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, Array.Empty<string>());

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no given-up deliveries of active webhooks to send again."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        CapturedRequest post = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal("?limit=200", post.Uri.Query);
        Assert.Null(post.Body);
        WebhookFixtures.AssertFreshKey(post);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_short_batch_is_not_the_end_only_an_empty_one_is()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, WebhookFixtures.Ids(1, 37), []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ 37 given-up deliveries queued again.", CheckLine], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.Equal(["?limit=200", "?limit=200"], Queries(cli));
    }

    [Fact]
    public async Task Every_batch_has_a_fresh_key_and_asks_for_200()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, WebhookFixtures.Ids(1, 200), WebhookFixtures.Ids(201, 200), WebhookFixtures.Ids(401, 37), []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ 437 given-up deliveries queued again.", CheckLine], cli.StdoutLines);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, Path);
        Assert.Equal(4, posts.Count);
        Assert.All(posts, WebhookFixtures.AssertFreshKey);
        Assert.Equal(4, posts.Select(WebhookFixtures.KeyOf).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["?limit=200", "?limit=200", "?limit=200", "?limit=200"], Queries(cli));
    }

    [Fact]
    public async Task An_older_server_that_caps_its_batches_lower_is_drained_to_the_end()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, WebhookFixtures.Ids(1, 50), WebhookFixtures.Ids(51, 50), WebhookFixtures.Ids(101, 20), []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ 120 given-up deliveries queued again.", CheckLine], cli.StdoutLines);
        Assert.Equal(4, cli.RequestsTo(HttpMethod.Post, Path).Count);
        Assert.DoesNotContain(MayRemain, cli.StdoutLines);
    }

    [Fact]
    public async Task The_limit_stops_the_run_and_more_may_remain()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, WebhookFixtures.Ids(1, 200), WebhookFixtures.Ids(201, 50), WebhookFixtures.Ids(251, 200));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--limit", "250");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ 250 given-up deliveries queued again.", CheckLine, MayRemain], cli.StdoutLines);
        Assert.Equal(["?limit=200", "?limit=50"], Queries(cli));
    }

    [Fact]
    public async Task The_limit_is_counted_over_short_batches()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, WebhookFixtures.Ids(1, 50), WebhookFixtures.Ids(51, 50), WebhookFixtures.Ids(101, 20), []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--limit", "120");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["?limit=120", "?limit=70", "?limit=20"], Queries(cli));
        Assert.Equal(["✓ 120 given-up deliveries queued again.", CheckLine, MayRemain], cli.StdoutLines);
    }

    [Fact]
    public async Task One_delivery_is_counted_in_the_singular()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, [WebhookFixtures.GivenUpId], []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ 1 given-up delivery queued again.", CheckLine], cli.StdoutLines);
    }

    [Fact]
    public async Task A_named_webhook_is_sent_as_the_subscription_of_every_batch()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerBatches(cli, WebhookFixtures.Ids(1, 20), WebhookFixtures.Ids(21, 20));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--webhook", WebhookFixtures.Address, "--limit", "20");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ 20 given-up deliveries queued again for hooks.example.com/kyberware.",
                CheckLine,
                "· More given-up deliveries may remain; run `kyberware webhooks deliveries replay-dead --webhook 1c4b7a90` again.",
            ],
            cli.StdoutLines);
        Assert.Equal(WebhookFixtures.WebhooksPath, cli.Requests[0].Uri.AbsolutePath);
        Assert.Equal(["?limit=20&subscription_id=" + WebhookFixtures.ActiveId], Queries(cli));
    }

    [Fact]
    public async Task A_named_webhook_without_given_up_deliveries_says_so()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerBatches(cli, Array.Empty<string>());

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--webhook", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Webhook 1c4b7a90 (hooks.example.com/kyberware) has no given-up deliveries to send again."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_removed_webhook_is_refused_before_any_batch()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--webhook", WebhookFixtures.RemovedShort);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ Webhook 5e2a9b13 (hooks.example.com/kyberware) was removed, so its given-up deliveries cannot be sent again.",
                "  Replays reach only active webhooks; `kyberware webhooks list` shows them.",
            ],
            cli.StderrLines);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_batch_that_repeats_a_delivery_stops_the_run()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, WebhookFixtures.Ids(1, 3), WebhookFixtures.Ids(3, 3), WebhookFixtures.Ids(10, 5));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ 5 given-up deliveries queued again.",
                CheckLine,
                "· See how the endpoint answers with `kyberware webhooks test <webhook>`.",
            ],
            cli.StdoutLines);
        Assert.Equal([Repeated], cli.StderrLines);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Post, Path).Count);
    }

    [Fact]
    public async Task A_repeat_for_a_named_webhook_names_it_in_the_test_command()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerBatches(cli, WebhookFixtures.Ids(1, 2), WebhookFixtures.Ids(2, 2));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--webhook", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· See how the endpoint answers with `kyberware webhooks test 1c4b7a90`.", cli.StdoutLines[^1]);
        Assert.Equal([Repeated], cli.StderrLines);
    }

    [Fact]
    public async Task A_failure_after_some_batches_says_how_many_were_sent_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            () => WebhookFixtures.ReplayResponse(WebhookFixtures.Ids(1, 100)),
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.ServerError, exit);
        string[] lines = cli.StderrLines;
        Assert.Equal("! 100 given-up deliveries were queued again before this failed.", lines[0]);
        Assert.StartsWith("✗ ", lines[1], StringComparison.Ordinal);
        Assert.Empty(cli.Stdout);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Post, Path).Count);
    }

    [Fact]
    public async Task A_failure_after_one_delivery_is_counted_in_the_singular()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            () => WebhookFixtures.ReplayResponse(WebhookFixtures.GivenUpId),
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("! 1 given-up delivery was queued again before this failed.", cli.StderrLines[0]);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_replay_is_refused_on_the_first_batch()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.Forbid(cli, HttpMethod.Post, Path);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError, "POST " + Path);
        Assert.DoesNotContain(cli.StderrLines, line => line.StartsWith("! ", StringComparison.Ordinal));
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_named_webhook_gets_the_change_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.WebhooksPath);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--webhook", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Ctrl_c_after_a_batch_says_how_many_were_sent_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            () => WebhookFixtures.ReplayResponse(WebhookFixtures.Ids(1, 37)),
            () =>
            {
                interrupt.Cancel();
                throw new OperationCanceledException(interrupt.Token);
            });

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(
            [
                "✗ The command was cancelled after 37 given-up deliveries were queued again.",
                "  Run `kyberware webhooks deliveries replay-dead` again to send the rest.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task Ctrl_c_on_the_first_batch_is_a_plain_cancellation()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerWith(HttpMethod.Post, Path, _ =>
        {
            interrupt.Cancel();
            throw new OperationCanceledException(interrupt.Token);
        });

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["✗ The command was cancelled."], cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task Json_is_one_document_over_every_batch()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string[] first = WebhookFixtures.Ids(1, 100);
        string[] second = WebhookFixtures.Ids(101, 37);
        AnswerBatches(cli, first, second, []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(137, result["replayed_count"]!.GetValue<int>());
        Assert.Equal(
            [.. first, .. second],
            result["delivery_ids"]!.AsArray().Select(id => id!.GetValue<string>()).ToArray());
        Assert.Equal(["✓ 137 given-up deliveries queued again.", CheckLine], cli.StderrLines);
    }

    [Fact]
    public async Task Json_of_a_run_that_sent_nothing_still_has_its_document()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, Array.Empty<string>());

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(0, result["replayed_count"]!.GetValue<int>());
        Assert.Empty(result["delivery_ids"]!.AsArray());
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_ids_joined()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, [WebhookFixtures.RetryingId, WebhookFixtures.GivenUpId], []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["replayed_count,delivery_ids", "2," + WebhookFixtures.RetryingId + ";" + WebhookFixtures.GivenUpId],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Yaml_is_one_document_over_every_batch()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, [WebhookFixtures.RetryingId], [WebhookFixtures.GivenUpId], []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("replayed_count: 2", cli.StdoutLines);
        Assert.Contains(WebhookFixtures.RetryingId, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(WebhookFixtures.GivenUpId, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verbose_names_every_batch_that_sent_deliveries_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerBatches(cli, WebhookFixtures.Ids(1, 100), [WebhookFixtures.GivenUpId], []);

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        string[] batches = cli.StderrLines.Where(line => line.StartsWith("Queued ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["Queued 100 given-up deliveries again (batch 1).", "Queued 1 given-up delivery again (batch 2)."], batches);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10001")]
    public async Task A_limit_outside_1_to_10000_is_refused_before_any_request(string limit)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--limit", limit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --limit must be between 1 and 10000.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    /// <summary>Answers the batches in order; the last one repeats.</summary>
    private static void AnswerBatches(CliHarness cli, params string[][] batches) =>
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            [.. batches.Select(ids => (Func<HttpResponseMessage>)(() => WebhookFixtures.ReplayResponse(ids)))]);

    /// <summary>The query of every batch, in order.</summary>
    private static string[] Queries(CliHarness cli) =>
        [.. cli.RequestsTo(HttpMethod.Post, Path).Select(request => request.Uri.Query)];
}
