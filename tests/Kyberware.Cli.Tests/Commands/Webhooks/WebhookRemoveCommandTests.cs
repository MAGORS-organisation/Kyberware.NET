using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookRemoveCommandTests
{
    private const string Question =
        "Type hooks.example.com to remove webhook 1c4b7a90 (hooks.example.com/kyberware gets no more events; its delivery history stays;"
        + " this cannot be undone):";

    private static readonly string DeletePath = WebhookFixtures.WebhookPath();

    [Fact]
    public async Task Typing_the_host_removes_the_webhook()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.Answer(HttpMethod.Delete, DeletePath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue("hooks.example.com");

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        CapturedRequest delete = Assert.Single(cli.RequestsTo(HttpMethod.Delete, DeletePath));
        Assert.Null(delete.Body);
        WebhookFixtures.AssertFreshKey(delete);
        Assert.Equal(
            [
                "✓ Webhook 1c4b7a90 removed: hooks.example.com/kyberware gets no more events.",
                "· Its delivery history stays, and deliveries still waiting for it are given up.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_host_is_accepted_in_any_case()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.Answer(HttpMethod.Delete, DeletePath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue(" HOOKS.Example.COM ");

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.Url);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, DeletePath));
    }

    [Fact]
    public async Task Another_answer_keeps_the_webhook()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.Prompt.Answers.Enqueue("hooks.example");

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, DeletePath));
        Assert.Equal(["· Webhook 1c4b7a90 was kept."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_kept_webhook_is_reported_as_not_removed_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WebhookFixtures.ActiveId, result["id"]!.GetValue<string>());
        Assert.Equal(WebhookFixtures.Url, result["url"]!.GetValue<string>());
        Assert.False(result["removed"]!.GetValue<bool>());
        Assert.Contains("· Webhook 1c4b7a90 was kept.", cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, DeletePath));
    }

    [Fact]
    public async Task Yes_removes_without_a_terminal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.Answer(HttpMethod.Delete, DeletePath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.Url, "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, DeletePath));
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.True(result["removed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "✓ Webhook 1c4b7a90 removed: hooks.example.com/kyberware gets no more events.",
                "· Its delivery history stays, and deliveries still waiting for it are given up.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_and_without_yes_nothing_is_removed()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Removing webhook 1c4b7a90 needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to remove it without asking.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, DeletePath));
    }

    [Fact]
    public async Task A_host_that_cannot_be_typed_asks_for_the_short_id()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        const string Broken = "https://hooks\u0001.example.com/kyberware";
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject(url: Broken));
        cli.Answer(HttpMethod.Delete, DeletePath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue("1C4B7A90");

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveId);

        Assert.Equal(ExitCodes.Success, exit);
        string question = Assert.Single(cli.Prompt.Questions);
        Assert.Equal(
            "Type 1c4b7a90 to remove webhook 1c4b7a90, whose host cannot be typed (https://hooks\uFFFD.example.com/kyberware gets no more"
                + " events; its delivery history stays; this cannot be undone):",
            question);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, DeletePath));
    }

    [Fact]
    public async Task An_already_removed_webhook_needs_no_request()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.RemovedShort);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Webhook 5e2a9b13 (hooks.example.com/kyberware) is already removed."], cli.StdoutLines);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.Requests);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task An_already_removed_webhook_counts_as_removed_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.RemovedObject());

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.RemovedShort, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["id,url,removed", WebhookFixtures.RemovedId + "," + WebhookFixtures.Url + ",true"], cli.StdoutLines);
        Assert.Equal(["· Webhook 5e2a9b13 (hooks.example.com/kyberware) is already removed."], cli.StderrLines);
    }

    [Fact]
    public async Task Yaml_carries_the_id_the_url_and_whether_it_was_removed()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.Answer(HttpMethod.Delete, DeletePath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort, "--yes", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("removed: true", cli.StdoutLines);
        Assert.Contains(
            cli.StdoutLines,
            line => line.StartsWith("id: ", StringComparison.Ordinal) && line.Contains(WebhookFixtures.ActiveId, StringComparison.Ordinal));
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("url: ", StringComparison.Ordinal));
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, DeletePath));
    }

    [Fact]
    public async Task A_webhook_that_is_gone_meanwhile_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerWith(
            HttpMethod.Delete,
            DeletePath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found", "No such webhook subscription."));

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort, "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ Webhook 1c4b7a90 is no longer there.", "  `kyberware webhooks list --all` shows the webhooks."], cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_remove_webhooks_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.Forbid(cli, HttpMethod.Delete, DeletePath);

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort, "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError, "DELETE " + DeletePath);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_webhooks_gets_the_change_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.WebhooksPath);

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_503_of_the_delete_is_not_retried_without_server_idempotency()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        cli.AnswerSequence(
            HttpMethod.Delete,
            DeletePath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.ServiceUnavailable),
            () => new HttpResponseMessage(HttpStatusCode.NoContent));

        int exit = await cli.RunAsync("webhooks", "remove", WebhookFixtures.ActiveShort, "--yes");

        Assert.Equal(ExitCodes.ServerError, exit);
        List<CapturedRequest> deletes = cli.RequestsTo(HttpMethod.Delete, DeletePath);
        Assert.Single(deletes);
        Assert.False(string.IsNullOrEmpty(WebhookFixtures.KeyOf(deletes[0])));
    }
}
