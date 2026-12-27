using System.Net;

using Kyberware.Cli.Commands.Webhooks.Deliveries;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Webhooks.Deliveries;

public sealed class DeadDeliveryReplayerTests
{
    private const string Path = WebhookFixtures.ReplayDeadPath;

    [Fact]
    public void A_batch_asks_for_its_size_and_names_the_webhook_when_given()
    {
        Assert.Equal(200, DeadDeliveryReplayer.BatchSize);
        Assert.Equal("/api/v1/webhooks/deliveries/replay-dead?limit=200", DeadDeliveryReplayer.PathOf(200, null));
        Assert.Equal(
            "/api/v1/webhooks/deliveries/replay-dead?limit=20&subscription_id=" + WebhookFixtures.ActiveId,
            DeadDeliveryReplayer.PathOf(20, Guid.Parse(WebhookFixtures.ActiveId)));
    }

    [Fact]
    public async Task An_empty_batch_drains_the_run()
    {
        using CliHarness cli = new();
        List<string> verbose = [];
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, verbose.Add);
        string[] first = WebhookFixtures.Ids(1, 3);
        AnswerBatches(cli, first, Array.Empty<string>());

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 10000, TestContext.Current.CancellationToken);

        Assert.Equal(DeadReplayStop.Drained, outcome.Stop);
        Assert.Null(outcome.Failure);
        Assert.Equal(first.Select(Guid.Parse).ToArray(), outcome.DeliveryIds);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Post, Path).Count);
        Assert.Equal(["Queued 3 given-up deliveries again (batch 1)."], verbose);
    }

    [Fact]
    public async Task A_first_empty_batch_drains_without_a_verbose_line()
    {
        using CliHarness cli = new();
        List<string> verbose = [];
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, verbose.Add);
        AnswerBatches(cli, Array.Empty<string>());

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 10000, TestContext.Current.CancellationToken);

        Assert.Equal(DeadReplayStop.Drained, outcome.Stop);
        Assert.Empty(outcome.DeliveryIds);
        Assert.Empty(verbose);
    }

    [Fact]
    public async Task Short_batches_do_not_end_the_run()
    {
        using CliHarness cli = new();
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, null);
        AnswerBatches(cli, WebhookFixtures.Ids(1, 50), WebhookFixtures.Ids(51, 50), WebhookFixtures.Ids(101, 20), Array.Empty<string>());

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 10000, TestContext.Current.CancellationToken);

        Assert.Equal(DeadReplayStop.Drained, outcome.Stop);
        Assert.Equal(120, outcome.DeliveryIds.Count);
        Assert.Equal(4, cli.RequestsTo(HttpMethod.Post, Path).Count);
    }

    [Fact]
    public async Task The_limit_shrinks_the_last_batch_and_stops_the_run()
    {
        using CliHarness cli = new();
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, null);
        AnswerBatches(cli, WebhookFixtures.Ids(1, 200), WebhookFixtures.Ids(201, 30));

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 230, TestContext.Current.CancellationToken);

        Assert.Equal(DeadReplayStop.LimitReached, outcome.Stop);
        Assert.Equal(230, outcome.DeliveryIds.Count);
        Assert.Equal(
            ["?limit=200", "?limit=30"],
            cli.RequestsTo(HttpMethod.Post, Path).Select(request => request.Uri.Query).ToArray());
    }

    [Fact]
    public async Task A_repeated_delivery_stops_the_run_and_keeps_the_new_ones_of_its_batch()
    {
        using CliHarness cli = new();
        List<string> verbose = [];
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, verbose.Add);
        AnswerBatches(cli, [WebhookFixtures.DeliveredId, WebhookFixtures.RetryingId], [WebhookFixtures.RetryingId, WebhookFixtures.GivenUpId]);

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 10000, TestContext.Current.CancellationToken);

        Assert.Equal(DeadReplayStop.Repeated, outcome.Stop);
        Assert.Equal(
            [Guid.Parse(WebhookFixtures.DeliveredId), Guid.Parse(WebhookFixtures.RetryingId), Guid.Parse(WebhookFixtures.GivenUpId)],
            outcome.DeliveryIds);
        Assert.Equal(
            ["Queued 2 given-up deliveries again (batch 1).", "Queued 2 given-up deliveries again (batch 2)."],
            verbose);
    }

    [Fact]
    public async Task One_delivery_is_named_in_the_singular()
    {
        using CliHarness cli = new();
        List<string> verbose = [];
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, verbose.Add);
        AnswerBatches(cli, [WebhookFixtures.GivenUpId], Array.Empty<string>());

        await replayer.RunAsync(null, 10000, TestContext.Current.CancellationToken);

        Assert.Equal(["Queued 1 given-up delivery again (batch 1)."], verbose);
    }

    [Fact]
    public async Task Every_batch_names_the_webhook_and_has_a_key_of_its_own()
    {
        using CliHarness cli = new();
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, null);
        AnswerBatches(cli, WebhookFixtures.Ids(1, 100), Array.Empty<string>());

        await replayer.RunAsync(Guid.Parse(WebhookFixtures.ActiveId), 10000, TestContext.Current.CancellationToken);

        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, Path);
        Assert.Equal(2, posts.Count);
        Assert.All(posts, post => Assert.Equal("?limit=200&subscription_id=" + WebhookFixtures.ActiveId, post.Uri.Query));
        Assert.NotEqual(WebhookFixtures.KeyOf(posts[0]), WebhookFixtures.KeyOf(posts[1]));
    }

    [Fact]
    public async Task A_refused_batch_is_returned_with_what_was_sent_before()
    {
        using CliHarness cli = new();
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, null);
        string[] first = WebhookFixtures.Ids(1, 100);
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            () => WebhookFixtures.ReplayResponse(first),
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 10000, TestContext.Current.CancellationToken);

        Assert.Equal(DeadReplayStop.Failed, outcome.Stop);
        Assert.Equal(100, outcome.DeliveryIds.Count);
        KyberwareApiException failure = Assert.IsType<KyberwareApiException>(outcome.Failure);
        Assert.Equal(500, failure.StatusCode);
    }

    [Fact]
    public async Task A_batch_without_an_answer_is_returned_as_a_failure()
    {
        using CliHarness cli = new();
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, null);
        cli.AnswerWith(HttpMethod.Post, Path, _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 10000, TestContext.Current.CancellationToken);

        Assert.Equal(DeadReplayStop.Failed, outcome.Stop);
        Assert.Empty(outcome.DeliveryIds);
        Assert.IsType<CliException>(outcome.Failure);
    }

    [Fact]
    public async Task Cancellation_is_returned_with_what_was_sent_before()
    {
        using CliHarness cli = new();
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, null);
        using CancellationTokenSource interrupt = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            () => WebhookFixtures.ReplayResponse(WebhookFixtures.Ids(1, 37)),
            () =>
            {
                interrupt.Cancel();
                throw new OperationCanceledException(interrupt.Token);
            });

        DeadReplayOutcome outcome = await replayer.RunAsync(null, 10000, interrupt.Token);

        Assert.Equal(DeadReplayStop.Cancelled, outcome.Stop);
        Assert.Equal(37, outcome.DeliveryIds.Count);
        Assert.IsAssignableFrom<OperationCanceledException>(outcome.Failure);
    }

    [Fact]
    public async Task A_limit_below_1_is_a_programming_error()
    {
        using CliHarness cli = new();
        DeadDeliveryReplayer replayer = await ReplayerAsync(cli, null);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => replayer.RunAsync(null, 0, TestContext.Current.CancellationToken));
        Assert.Empty(cli.Requests);
    }

    private static async Task<DeadDeliveryReplayer> ReplayerAsync(CliHarness cli, Action<string>? verboseLog)
    {
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext("webhooks", "deliveries", "replay-dead");
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        return new DeadDeliveryReplayer(context.CreateApiClient(profile), verboseLog);
    }

    private static void AnswerBatches(CliHarness cli, params string[][] batches) =>
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            [.. batches.Select(ids => (Func<HttpResponseMessage>)(() => WebhookFixtures.ReplayResponse(ids)))]);
}
