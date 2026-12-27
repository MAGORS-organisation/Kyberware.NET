using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Webhooks.Deliveries;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Webhooks.Deliveries;

public sealed class DeliveryListCommandTests
{
    private const string Scripts = " · for scripts: --json";

    private const string ReplayDead = " · given up: kyberware webhooks deliveries replay-dead";

    private const string OlderNotShown =
        "! Only the newest 100 deliveries were read, so older ones are not shown. Add a larger --limit, at most 10000, to read more.";

    private const string RemovedDeliveryId = "0193a7d0-5e6f-7a71-8c2d-6e8f0a4b5c17";

    private const string OrphanDeliveryId = "0193a7d0-6f70-7b82-9d3e-7f9a1b5c6d28";

    [Fact]
    public async Task The_table_shows_the_deliveries_of_the_active_webhooks_with_their_state()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Delivered(), WebhookFixtures.Retrying(), WebhookFixtures.GivenUp());

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal(["ID", "Time", "Event", "Webhook", "Status", "Result"], WebhookFixtures.Cells(lines[0]));
        Assert.Equal(
            ["7a1c2d84", "2026-12-05 21:13", "attribution.created", "hooks.example.com/kyberware", "delivered", "HTTP 200"],
            WebhookFixtures.Cells(lines[1]));
        Assert.Equal(
            ["8d2e3f95", "2026-12-05 21:12", "attribution.created", "hooks.example.com/kyberware", "retrying", "HTTP 503 · try 3 at 2026-12-05 21:15"],
            WebhookFixtures.Cells(lines[2]));
        Assert.Equal(
            ["9f3a4b06", "2026-12-05 20:40", "link.quarantined", "hooks.example.com/kyberware", "given up", "HTTP 410 · 1 attempt"],
            WebhookFixtures.Cells(lines[3]));
        Assert.Equal("· 3 deliveries" + ReplayDead + Scripts, lines[4]);
        Assert.Empty(cli.StderrLines);
        WebhookFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Without_options_the_list_reads_100_deliveries_and_every_webhook()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Delivered());

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [WebhookFixtures.WebhooksPath, WebhookFixtures.DeliveriesPath],
            cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.Equal("?include_deleted=true&limit=200", cli.Requests[0].Uri.Query);
        Assert.Equal("?limit=100", cli.Requests[1].Uri.Query);
    }

    [Fact]
    public async Task The_default_set_is_exactly_the_one_status_counts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject[] webhooks = [WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject()];
        JsonObject[] deliveries =
        [
            WebhookFixtures.GivenUp(),
            WebhookFixtures.GivenUp(RemovedDeliveryId, WebhookFixtures.RemovedId),
            WebhookFixtures.Retrying(),
            WebhookFixtures.Delivered(OrphanDeliveryId, WebhookFixtures.OtherId),
        ];
        WebhookFixtures.AnswerWebhooks(cli, webhooks);
        WebhookFixtures.AnswerDeliveries(cli, deliveries);

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] rows = cli.StdoutLines[1..^1];
        Assert.Equal(["9f3a4b06", "8d2e3f95"], rows.Select(row => WebhookFixtures.Cells(row)[0]).ToArray());
        Assert.Equal("· 2 of the newest 4 deliveries" + ReplayDead + Scripts, cli.StdoutLines[^1]);

        StatusItem status = HealthChecks.WebhooksItem(
            new Readout<IReadOnlyList<WebhookResponse>>(ReadoutState.Read, webhooks.Select(WorkspaceFixtures.Read<WebhookResponse>).ToArray(), null),
            new Readout<IReadOnlyList<WebhookDeliveryResponse>>(
                ReadoutState.Read,
                deliveries.Select(WorkspaceFixtures.Read<WebhookDeliveryResponse>).ToArray(),
                null));
        int givenUp = rows.Count(row => WebhookFixtures.Cells(row)[4] == "given up");
        Assert.Equal(1, givenUp);
        Assert.Equal("1 delivery was given up, among the newest 4", status.Summary);
    }

    [Fact]
    public async Task All_adds_the_deliveries_of_removed_and_unknown_webhooks()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());
        WebhookFixtures.AnswerDeliveries(
            cli,
            WebhookFixtures.Delivered(),
            WebhookFixtures.GivenUp(RemovedDeliveryId, WebhookFixtures.RemovedId),
            WebhookFixtures.Delivered(OrphanDeliveryId, WebhookFixtures.OtherId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal("hooks.example.com/kyberware (removed)", WebhookFixtures.Cells(lines[2])[3]);
        Assert.Equal("webhook 6f3b0c24", WebhookFixtures.Cells(lines[3])[3]);
        Assert.Equal("· 3 deliveries" + Scripts, lines[4]);
        Assert.Equal("?limit=100", cli.Requests[1].Uri.Query);
    }

    [Theory]
    [InlineData(WebhookFixtures.RemovedShort)]
    [InlineData(WebhookFixtures.Url)]
    public async Task A_named_webhook_is_sent_as_its_id_even_when_it_is_removed(string reference)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.GivenUp(RemovedDeliveryId, WebhookFixtures.RemovedId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--webhook", reference);

        Assert.Equal(ExitCodes.Success, exit);
        Dictionary<string, string> query = WebhookFixtures.Query(cli.Requests[1]);
        Assert.Equal("100", query["limit"]);
        Assert.Equal(WebhookFixtures.RemovedId, query["subscription_id"]);
        Assert.False(query.ContainsKey("include_payload"));
        Assert.Equal("hooks.example.com/kyberware (removed)", WebhookFixtures.Cells(cli.StdoutLines[1])[3]);
        Assert.Equal("· 1 delivery" + Scripts, cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_given_up_delivery_of_the_named_webhook_points_at_replay_dead_for_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.GivenUp());

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--webhook", WebhookFixtures.ActiveShort, "--limit", "5");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("?subscription_id=" + WebhookFixtures.ActiveId + "&limit=5", cli.Requests[1].Uri.Query);
        Assert.Equal("· 1 delivery" + ReplayDead + " --webhook 1c4b7a90" + Scripts, cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_retrying_delivery_points_at_replay_of_the_first_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Delivered(), WebhookFixtures.Retrying());

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 2 deliveries · send one now: kyberware webhooks deliveries replay 8d2e3f95" + Scripts, cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_given_up_delivery_of_a_removed_webhook_points_nowhere()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.GivenUp(RemovedDeliveryId, WebhookFixtures.RemovedId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 1 delivery" + Scripts, cli.StdoutLines[^1]);
    }

    [Theory]
    [InlineData("failed", new[] { "8d2e3f95", "9f3a4b06", "a4b5c6d7" })]
    [InlineData("given-up", new[] { "9f3a4b06" })]
    [InlineData("dead", new[] { "9f3a4b06" })]
    [InlineData("retrying", new[] { "8d2e3f95" })]
    [InlineData("waiting", new[] { "c6d7e8f9" })]
    [InlineData("pending", new[] { "8d2e3f95", "c6d7e8f9" })]
    [InlineData("Delivered", new[] { "7a1c2d84" })]
    public async Task The_status_filters_the_page(string status, string[] shown)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(
            cli,
            WebhookFixtures.Delivered(),
            WebhookFixtures.Retrying(),
            WebhookFixtures.GivenUp(),
            WebhookFixtures.DeliveryObject("0193a7d0-7a8b-7c93-ae4f-8a0ba4b5c6d7", status: "failed", lastError: "Refused."),
            WebhookFixtures.Waiting("0193a7d0-8b9c-7da4-bf50-9b1cc6d7e8f9"));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--status", status);

        Assert.Equal(ExitCodes.Success, exit);
        string[] rows = cli.StdoutLines[1..^1];
        Assert.Equal(shown, rows.Select(row => WebhookFixtures.Cells(row)[0]).ToArray());
        Assert.StartsWith(
            "· " + shown.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " of the newest 5 deliveries",
            cli.StdoutLines[^1],
            StringComparison.Ordinal);
        Assert.Equal("?limit=100", cli.Requests[1].Uri.Query);
    }

    [Fact]
    public async Task An_unknown_status_from_the_server_is_shown_as_sent()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.DeliveryObject(WebhookFixtures.DeliveredId, status: "paused"));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] cells = WebhookFixtures.Cells(cli.StdoutLines[1]);
        Assert.Equal("paused", cells[4]);
        Assert.Equal("-", cells[5]);
    }

    [Fact]
    public async Task Server_texts_are_told_in_cli_words_and_long_errors_are_cut()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        string longError = "The endpoint did not answer within 10 seconds, so the attempt was abandoned by the worker.";
        WebhookFixtures.AnswerDeliveries(
            cli,
            WebhookFixtures.DeliveryObject(WebhookFixtures.GivenUpId, status: "dead", attempt: 1, lastError: "The subscription is no longer active."),
            WebhookFixtures.DeliveryObject(WebhookFixtures.RetryingId, status: "dead", attempt: 6, lastError: longError));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("webhook removed · 1 attempt", WebhookFixtures.Cells(cli.StdoutLines[1])[5]);
        Assert.Equal(longError[..59] + "… · 6 attempts", WebhookFixtures.Cells(cli.StdoutLines[2])[5]);
    }

    [Fact]
    public async Task No_delivery_at_all_says_so()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli);

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no webhook deliveries yet."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task No_delivery_of_the_named_webhook_names_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli);

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--webhook", WebhookFixtures.Address);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Webhook 1c4b7a90 has no deliveries yet."], cli.StdoutLines);
    }

    [Fact]
    public async Task Only_deliveries_of_removed_webhooks_point_at_all()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());
        WebhookFixtures.AnswerDeliveries(
            cli,
            WebhookFixtures.GivenUp(RemovedDeliveryId, WebhookFixtures.RemovedId),
            WebhookFixtures.Delivered(OrphanDeliveryId, WebhookFixtures.RemovedId));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--status", "failed");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· The newest 2 deliveries all belong to removed webhooks. --all shows them."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_status_that_left_nothing_names_it_as_typed_in_lower_case()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Delivered());

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--status", " Given-Up ");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· No delivery among the newest 1 has the status given-up."], cli.StdoutLines);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10001")]
    public async Task A_limit_outside_1_to_10000_is_refused_before_any_request(string limit)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--limit", limit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --limit must be between 1 and 10000.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_unknown_status_is_refused_before_any_request()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--status", "stuck");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ \"stuck\" is not a known status. Use one of: failed, given-up, retrying, waiting, delivered.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("json")]
    [InlineData("csv")]
    public async Task Older_deliveries_than_the_newest_100_are_warned_about(string format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerPages(WebhookFixtures.DeliveriesPath, Many(101));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--output", format);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(OlderNotShown, cli.StderrLines[^1]);
    }

    [Fact]
    public async Task Older_deliveries_are_warned_about_also_when_the_filters_left_fewer_rows()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerPages(WebhookFixtures.DeliveriesPath, Many(101));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--status", "failed");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· No delivery among the newest 100 has the status failed."], cli.StdoutLines);
        Assert.Equal([OlderNotShown], cli.StderrLines);
    }

    [Fact]
    public async Task A_limit_above_a_page_reads_more_than_one_page()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerPages(WebhookFixtures.DeliveriesPath, Many(500));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--limit", "450", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(450, JsonNode.Parse(cli.Stdout)!.AsArray().Count);
        Assert.Equal(
            ["200", "200", "50"],
            cli.RequestsTo(HttpMethod.Get, WebhookFixtures.DeliveriesPath).Select(request => WebhookFixtures.Query(request)["limit"]).ToArray());
        Assert.Equal(
            ["! Only the newest 450 deliveries were read, so older ones are not shown. Add a larger --limit, at most 10000, to read more."],
            cli.StderrLines);
    }

    [Fact]
    public async Task At_the_largest_limit_the_warning_offers_no_larger_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerPages(WebhookFixtures.DeliveriesPath, Many(10001));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--limit", "10000", "--status", "failed");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["! Only the newest 10,000 deliveries were read, so older ones are not shown."], cli.StderrLines);
        Assert.Equal(50, cli.RequestsTo(HttpMethod.Get, WebhookFixtures.DeliveriesPath).Count);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(100)]
    public async Task Without_older_deliveries_there_is_no_warning(int count)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerPages(WebhookFixtures.DeliveriesPath, Many(count));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.StderrLines);
        Assert.StartsWith("· " + count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " deliveries", cli.StdoutLines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Payload_shows_each_body_below_the_table()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Delivered(payload: WebhookFixtures.Payload));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--payload");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("?include_payload=true&limit=100", cli.Requests[1].Uri.Query);
        string[] lines = cli.StdoutLines;
        Assert.Equal(
            [
                string.Empty,
                "Delivery 7a1c2d84 · attribution.created · 2026-12-05 21:13",
                "  Body  " + WebhookFixtures.Payload,
                "· 1 delivery" + Scripts,
            ],
            lines[2..]);
    }

    [Fact]
    public async Task Json_carries_the_payload_when_asked()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Delivered(payload: WebhookFixtures.Payload));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--payload", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode delivery = Assert.Single(JsonNode.Parse(cli.Stdout)!.AsArray())!;
        Assert.Equal(WebhookFixtures.DeliveredId, delivery["id"]!.GetValue<string>());
        Assert.Equal(WebhookFixtures.ActiveId, delivery["subscription_id"]!.GetValue<string>());
        Assert.Equal(WebhookFixtures.Payload, delivery["payload"]!.GetValue<string>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Yaml_lists_the_deliveries()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Retrying());

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(WebhookFixtures.RetryingId, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("status: pending", cli.StdoutLines.Select(line => line.Trim()));
    }

    [Fact]
    public async Task Csv_names_the_webhook_and_the_state_and_carries_the_payload_last()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Retrying());

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,webhook_id,url,event,status,state,attempt,response_code,last_error,next_attempt_at,created_at,delivered_at",
                WebhookFixtures.RetryingId + "," + WebhookFixtures.ActiveId + "," + WebhookFixtures.Url
                    + ",attribution.created,pending,retrying,2,503,The endpoint answered 503 Service Unavailable.,"
                    + "2026-12-05T21:15:00.0000000+00:00,2026-12-05T21:12:00.0000000+00:00,",
            ],
            cli.StdoutLines);
        Assert.DoesNotContain("subscription", cli.Stdout, StringComparison.Ordinal);

        cli.ClearOutput();
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.Delivered(payload: "{\"a\":1}"));
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("webhooks", "deliveries", "list", "--payload", "--output", "csv"));
        Assert.EndsWith(",payload", cli.StdoutLines[0], StringComparison.Ordinal);
        Assert.EndsWith(",\"{\"\"a\"\":1}\"", cli.StdoutLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_deliveries_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.DeliveriesPath);

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ReadWebhooksError, "GET " + WebhookFixtures.DeliveriesPath);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_webhooks_is_refused_with_the_same_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.WebhooksPath);

        int exit = await cli.RunAsync("webhooks", "deliveries", "list");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ReadWebhooksError);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public void The_footer_has_each_of_its_forms()
    {
        WebhookResponse active = WorkspaceFixtures.Read<WebhookResponse>(WebhookFixtures.WebhookObject());
        Dictionary<Guid, WebhookResponse> webhooks = new() { [active.Id] = active };
        WebhookDeliveryResponse delivered = WorkspaceFixtures.Read<WebhookDeliveryResponse>(WebhookFixtures.Delivered());
        WebhookDeliveryResponse retrying = WorkspaceFixtures.Read<WebhookDeliveryResponse>(WebhookFixtures.Retrying());
        WebhookDeliveryResponse givenUp = WorkspaceFixtures.Read<WebhookDeliveryResponse>(WebhookFixtures.GivenUp());

        Assert.Equal("1 delivery" + Scripts, DeliveryListCommand.Footer([delivered], 1, webhooks, null));
        Assert.Equal("1 of the newest 3 deliveries" + Scripts, DeliveryListCommand.Footer([delivered], 3, webhooks, null));
        Assert.Equal(
            "2 deliveries · send one now: kyberware webhooks deliveries replay 8d2e3f95" + Scripts,
            DeliveryListCommand.Footer([delivered, retrying], 2, webhooks, null));
        Assert.Equal(
            "2 deliveries" + ReplayDead + Scripts,
            DeliveryListCommand.Footer([retrying, givenUp], 2, webhooks, null));
        Assert.Equal(
            "1 delivery" + ReplayDead + " --webhook 1c4b7a90" + Scripts,
            DeliveryListCommand.Footer([givenUp], 1, webhooks, active));
    }

    private static JsonObject[] Many(int count) =>
        Enumerable.Range(1, count)
            .Select(number => WebhookFixtures.Delivered(WebhookFixtures.NumberedDeliveryId(number)))
            .ToArray();
}
