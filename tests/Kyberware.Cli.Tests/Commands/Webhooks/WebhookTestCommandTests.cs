using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookTestCommandTests
{
    private const string GivenUpAtOnce = " Real deliveries that get this answer are given up at once.";

    private const string RedirectHint =
        "  The endpoint redirects, and Kyberware does not follow redirects. Add the final address with"
        + " `kyberware webhooks add <url> --event <event>`, then remove this webhook.";

    private const string SecretHint =
        "  Check that the endpoint verifies the signature with this webhook's signing secret. If the secret is lost,"
        + " add a new webhook with `kyberware webhooks add` and remove this one.";

    private const string PathHint = "  Check the path of the address: the endpoint must accept POST requests there.";

    private const string BusyHint = "  The endpoint failed or was busy; check its logs, then run `kyberware webhooks test 1c4b7a90` again.";

    private const string RefusedHint =
        "  The endpoint refused the event; check its logs for the reason, then run `kyberware webhooks test 1c4b7a90` again.";

    private const string ReachableHint =
        "  Check that hooks.example.com is reachable from the Kyberware server over HTTPS, then run `kyberware webhooks test 1c4b7a90` again.";

    private const string PublicAddressHint =
        "  Point hooks.example.com at a public address, or add a webhook with a public HTTPS address"
        + " (`kyberware webhooks add <url> --event <event>`) and remove this one.";

    private const string UnsendableHint =
        "  Nothing was sent. The webhook settings of the server or the address of this webhook need a change;"
        + " ask the operator of the Kyberware server.";

    private static readonly string TestPath = WebhookFixtures.TestPath();

    [Fact]
    public async Task A_delivered_test_names_the_status_and_the_time()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.DeliveredTest());

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ Test event delivered: hooks.example.com/kyberware answered HTTP 200 in 182 ms."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, TestPath));
        Assert.Null(post.Body);
        WebhookFixtures.AssertFreshKey(post);
        Assert.DoesNotContain("webhook.test", cli.Stdout, StringComparison.Ordinal);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_delivered_test_without_a_status_names_the_time()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.TestObject("delivered", elapsedMs: 1204));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.Address);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ Test event delivered to hooks.example.com/kyberware in 1,204 ms."], cli.StdoutLines);
    }

    [Theory]
    [InlineData(301, true, RedirectHint)]
    [InlineData(401, true, SecretHint)]
    [InlineData(403, true, SecretHint)]
    [InlineData(404, true, PathHint)]
    [InlineData(405, true, PathHint)]
    [InlineData(410, true, PathHint)]
    [InlineData(408, false, BusyHint)]
    [InlineData(429, false, BusyHint)]
    [InlineData(500, false, BusyHint)]
    [InlineData(503, false, BusyHint)]
    [InlineData(418, true, RefusedHint)]
    public async Task A_refused_test_names_the_status_and_what_to_check(int code, bool givenUp, string hint)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.RefusedTest(code));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string message = "✗ The test event was not accepted: hooks.example.com/kyberware answered HTTP "
            + code.ToString(CultureInfo.InvariantCulture) + " after 96 ms." + (givenUp ? GivenUpAtOnce : string.Empty);
        Assert.Equal([message, hint], cli.StderrLines);
        Assert.DoesNotContain("The endpoint answered", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Stdout);
    }

    [Theory]
    [InlineData("The endpoint did not answer within 10 seconds.", "The endpoint did not answer within 10 seconds.")]
    [InlineData("The connection was refused", "The connection was refused.")]
    [InlineData(null, "no answer.")]
    public async Task A_test_that_reached_no_endpoint_says_why(string? error, string reason)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.NoAnswerTest(error));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["✗ The test event did not reach hooks.example.com/kyberware: " + reason, ReachableHint], cli.StderrLines);
    }

    [Theory]
    [InlineData("The destination resolves only to addresses that are not permitted targets. (hooks.example.com:443)", "the host has no public address, so the server refuses it.")]
    [InlineData("The destination resolves only to addresses that are not permitted targets.", "the host has no public address, so the server refuses it.")]
    [InlineData("The destination host is an internal name and is never a permitted target. (hooks.example.com:443)", "the host is an internal name, which the server refuses.")]
    [InlineData("The destination host is an internal name and is never a permitted target.", "the host is an internal name, which the server refuses.")]
    public async Task A_host_the_server_refuses_points_at_a_public_address(string error, string reason)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.NoAnswerTest(error));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["✗ The test event did not reach hooks.example.com/kyberware: " + reason, PublicAddressHint], cli.StderrLines);
    }

    [Theory]
    [InlineData("The destination URL is not a permitted target.", "the server's rules no longer allow this address.")]
    [InlineData("The subscription secret could not be decrypted; the delivery was not sent.", "the server cannot read the webhook's secret.")]
    [InlineData("The signing key is unavailable", "The signing key is unavailable.")]
    public async Task An_unsendable_test_sent_nothing(string error, string reason)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.UnsendableTest(error));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["✗ The server could not send the test event: " + reason, UnsendableHint], cli.StderrLines);
        Assert.DoesNotContain("subscription", cli.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_unknown_outcome_asks_for_the_matching_release()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.TestObject("queued"));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The server reported the test as \"queued\", which this version of the Kyberware CLI does not know.",
                "  Install the Kyberware CLI release that matches the server's version.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_removed_webhook_is_tested_anyway()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());
        AnswerTest(cli, WebhookFixtures.DeliveredTest(), WebhookFixtures.TestPath(WebhookFixtures.RemovedId));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.RemovedShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "· Webhook 5e2a9b13 (hooks.example.com/kyberware) is removed, so it gets no events; the test event is sent anyway.",
                "✓ Test event delivered: hooks.example.com/kyberware answered HTTP 200 in 182 ms.",
            ],
            cli.StdoutLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, WebhookFixtures.TestPath(WebhookFixtures.RemovedId)));
    }

    [Fact]
    public async Task Json_writes_the_document_before_the_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.RefusedTest(404));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort, "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.False(result["delivered"]!.GetValue<bool>());
        Assert.Equal("failed", result["outcome"]!.GetValue<string>());
        Assert.Equal(404, result["response_code"]!.GetValue<int>());
        Assert.Contains("webhook.test", result["payload"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("✗ The test event was not accepted: ", cli.StderrLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_writes_one_row_before_the_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.RefusedTest(404));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort, "--output", "csv");

        Assert.Equal(ExitCodes.InvalidData, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal("webhook_id,delivered,outcome,response_code,error,elapsed_ms,signing_key_id,payload", lines[0]);
        Assert.StartsWith(WebhookFixtures.ActiveId + ",false,failed,404,The endpoint answered 404.,96," + WebhookFixtures.SigningKeyId + ",", lines[1], StringComparison.Ordinal);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("✗ The test event was not accepted: ", cli.StderrLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_of_a_delivered_test_is_followed_by_the_success_line_on_standard_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.DeliveredTest());

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.StdoutLines.Length);
        Assert.Equal(["✓ Test event delivered: hooks.example.com/kyberware answered HTTP 200 in 182 ms."], cli.StderrLines);
    }

    [Fact]
    public async Task Yaml_carries_the_answer_of_the_server()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        AnswerTest(cli, WebhookFixtures.DeliveredTest());

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort, "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("delivered: true", cli.StdoutLines);
        Assert.Contains("outcome: delivered", cli.StdoutLines);
        Assert.Contains("response_code: 200", cli.StdoutLines);
        Assert.Equal(["✓ Test event delivered: hooks.example.com/kyberware answered HTTP 200 in 182 ms."], cli.StderrLines);
    }

    [Fact]
    public async Task A_webhook_that_is_gone_meanwhile_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerWith(
            HttpMethod.Post,
            TestPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found", "No such webhook subscription."));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ Webhook 1c4b7a90 is no longer there.", "  `kyberware webhooks list --all` shows the webhooks."], cli.StderrLines);
    }

    [Fact]
    public async Task A_test_is_not_sent_again_after_a_503()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerSequence(
            HttpMethod.Post,
            TestPath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.ServiceUnavailable),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WebhookFixtures.DeliveredTest().ToJsonString()));

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.ServerError, exit);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, TestPath);
        Assert.Single(posts);
        Assert.False(string.IsNullOrEmpty(WebhookFixtures.KeyOf(posts[0])));
    }

    [Fact]
    public async Task A_key_that_may_not_test_webhooks_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.Forbid(cli, HttpMethod.Post, TestPath);

        int exit = await cli.RunAsync("webhooks", "test", WebhookFixtures.ActiveShort, "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError, "POST " + TestPath);
        Assert.Empty(cli.Stdout);
    }

    private static void AnswerTest(CliHarness cli, JsonObject result, string? path = null) =>
        cli.Answer(HttpMethod.Post, path ?? TestPath, HttpStatusCode.OK, result.ToJsonString());
}
