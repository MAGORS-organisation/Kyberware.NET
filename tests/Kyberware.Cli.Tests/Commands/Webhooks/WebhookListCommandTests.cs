using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Webhooks;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookListCommandTests
{
    private const string Footer = " · deliveries: kyberware webhooks deliveries list · for scripts: --json";

    [Fact]
    public async Task The_table_shows_the_active_webhooks_and_counts_the_removed_ones()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());

        int exit = await cli.RunAsync("webhooks", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(3, lines.Length);
        Assert.Equal(["ID", "URL", "Events", "Status", "Created"], WebhookFixtures.Cells(lines[0]));
        Assert.Equal(
            ["1c4b7a90", WebhookFixtures.Url, "attribution.created, link.quarantined", "active", "2026-12-01 10:00"],
            WebhookFixtures.Cells(lines[1]));
        Assert.Equal("· 1 webhook · 1 removed, shown with --all" + Footer, lines[2]);
        Assert.Empty(cli.StderrLines);
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(WebhookFixtures.WebhooksPath, request.Uri.AbsolutePath);
        Assert.Equal("?include_deleted=true&limit=200", request.Uri.Query);
        WebhookFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task All_shows_the_removed_webhooks_as_removed()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(
            cli,
            WebhookFixtures.WebhookObject(),
            WebhookFixtures.RemovedObject(),
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, "https://other.example.com/hook", events: ["attribution.created"]));

        int exit = await cli.RunAsync("webhooks", "list", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal("removed", WebhookFixtures.Cells(lines[2])[3]);
        Assert.Equal("5e2a9b13", WebhookFixtures.Cells(lines[2])[0]);
        Assert.Equal(["6f3b0c24", "https://other.example.com/hook", "attribution.created", "active", "2026-12-01 10:00"], WebhookFixtures.Cells(lines[3]));
        Assert.Equal("· 3 webhooks" + Footer, lines[4]);
    }

    [Fact]
    public async Task Several_hidden_webhooks_are_counted()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(
            cli,
            WebhookFixtures.WebhookObject(),
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId),
            WebhookFixtures.RemovedObject(),
            WebhookFixtures.RemovedObject(WebhookFixtures.SameTailId));

        int exit = await cli.RunAsync("webhooks", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 2 webhooks · 2 removed, shown with --all" + Footer, cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task An_empty_workspace_says_how_to_add_a_webhook()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);

        int exit = await cli.RunAsync("webhooks", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["· There are no webhooks yet. Add one with `kyberware webhooks add <url> --event attribution.created`."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Only_removed_webhooks_point_at_all()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());

        int exit = await cli.RunAsync("webhooks", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no active webhooks. --all shows the removed one."], cli.StdoutLines);
    }

    [Fact]
    public async Task Several_removed_webhooks_are_counted_in_the_empty_text()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject(), WebhookFixtures.RemovedObject(WebhookFixtures.SameTailId));

        int exit = await cli.RunAsync("webhooks", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no active webhooks. --all shows the 2 removed ones."], cli.StdoutLines);
    }

    [Fact]
    public void The_footer_counts_in_the_singular_and_the_plural()
    {
        Assert.Equal("1 webhook" + Footer, WebhookListCommand.Footer(1, 0, all: false));
        Assert.Equal("1,204 webhooks" + Footer, WebhookListCommand.Footer(1204, 0, all: false));
        Assert.Equal("2 webhooks · 3 removed, shown with --all" + Footer, WebhookListCommand.Footer(2, 3, all: false));
        Assert.Equal("2 webhooks" + Footer, WebhookListCommand.Footer(2, 3, all: true));
    }

    [Fact]
    public async Task Json_is_the_array_of_the_webhooks_shown()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());

        int exit = await cli.RunAsync("webhooks", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray array = JsonNode.Parse(cli.Stdout)!.AsArray();
        JsonNode webhook = Assert.Single(array)!;
        Assert.Equal(WebhookFixtures.ActiveId, webhook["id"]!.GetValue<string>());
        Assert.Equal(WebhookFixtures.Url, webhook["url"]!.GetValue<string>());
        Assert.True(webhook["is_active"]!.GetValue<bool>());
        Assert.Equal(2, webhook["event_types"]!.AsArray().Count);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Yaml_lists_the_webhooks()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());

        int exit = await cli.RunAsync("webhooks", "list", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(WebhookFixtures.ActiveId, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("is_active: true", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_joins_the_events_with_semicolons()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());

        int exit = await cli.RunAsync("webhooks", "list", "--all", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,url,events,active,created_at",
                WebhookFixtures.ActiveId + "," + WebhookFixtures.Url + ",attribution.created;link.quarantined,true,2026-12-01T10:00:00.0000000+00:00",
                WebhookFixtures.RemovedId + "," + WebhookFixtures.Url + ",attribution.created;link.quarantined,false,2026-12-01T10:00:00.0000000+00:00",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_read_webhooks_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.WebhooksPath);

        int exit = await cli.RunAsync("webhooks", "list", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ReadWebhooksError, "GET " + WebhookFixtures.WebhooksPath);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_rate_limited_read_is_waited_out()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Get,
            WebhookFixtures.WebhooksPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.Webhooks(WebhookFixtures.WebhookObject())));

        int exit = await cli.RunAsync("webhooks", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays);
        Assert.Equal("· 1 webhook" + Footer, cli.StdoutLines[^1]);
    }
}
