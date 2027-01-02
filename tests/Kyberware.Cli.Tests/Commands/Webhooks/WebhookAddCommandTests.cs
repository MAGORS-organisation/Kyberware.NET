using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Http;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookAddCommandTests
{
    private const string Path = WebhookFixtures.WebhooksPath;

    private const string Added =
        "✓ Webhook 1c4b7a90 added: attribution.created and link.quarantined events go to hooks.example.com/kyberware.";

    private const string SecretLine = "  Signing secret  " + WebhookFixtures.Secret;

    private const string CopyWarning = "! Copy the signing secret now: Kyberware shows it only this once.";

    private const string HeadersLine =
        "· Each delivery is a POST with the headers Kyberware-Event (the event) and Kyberware-Signature: t=<unix time>,"
        + " v1=<HMAC-SHA256>, v2=<Ed25519>, kid=<key id>. Ignore a part that you do not know: a later release can add one.";

    private const string SymmetricLine =
        "· To check v1, decode the signing secret from base64 and compute HMAC-SHA256 over t, a dot and the raw body;"
        + " compare in constant time and refuse a t more than 5 minutes old.";

    private const string JwksLine = "· To check v2 without the secret, verify it over t, a dot, the webhook id " + WebhookFixtures.ActiveId
        + ", a dot and the raw body, with the key kid from https://go.example.test/.well-known/jwks.json."
        + " Store the id now, and never take it from a request.";

    private const string KeyLine = JwksLine + " The current key is whsk-2026-12.";

    private const string TestLine = "· Send a test event now with `kyberware webhooks test 1c4b7a90`.";

    private const string MaybeCreatedHint =
        "  A webhook may have been created without its secret reaching you; `kyberware webhooks list` shows it,"
        + " and `kyberware webhooks remove <webhook>` removes it.";

    private const string PreReadSkipped = "Could not read the webhooks, so other webhooks on this address are not checked.";

    private const string FourthId = "0193a7c2-9f53-7d84-bf61-3a7c2d5e8f17";

    private const string FifthId = "0193a7c2-a064-7e95-8a72-4b8d3e6f9028";

    private const string SixthId = "0193a7c2-b175-7fa6-9b83-5c9e4f7a0139";

    [Fact]
    public async Task The_secret_is_shown_once_with_how_to_check_the_signatures()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created,link.quarantined");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Added, SecretLine, HeadersLine, SymmetricLine, KeyLine, TestLine], cli.StdoutLines);
        Assert.Equal([CopyWarning], cli.StderrLines);
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_body_holds_the_trimmed_url_and_the_events_in_their_canonical_spelling()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync(
            "webhooks",
            "add",
            "  " + WebhookFixtures.Url + " ",
            "--event",
            "Attribution.Created, LINK.QUARANTINED",
            "--event",
            "attribution.created");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
        AssertBody("""{"url":"https://hooks.example.com/kyberware","event_types":["attribution.created","link.quarantined"]}""", post);
        Assert.DoesNotContain("is_active", post.Body, StringComparison.Ordinal);
        WebhookFixtures.AssertFreshKey(post);
        Assert.Equal(string.Empty, post.Uri.Query);
    }

    [Fact]
    public async Task The_active_webhooks_are_read_first()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post], cli.Requests.Select(request => request.Method).ToArray());
        CapturedRequest read = cli.Requests[0];
        Assert.Equal("?limit=200", read.Uri.Query);
        Assert.False(read.Headers.ContainsKey("Idempotency-Key"));
    }

    [Fact]
    public async Task A_server_that_is_too_old_gets_no_webhook()
    {
        using CliHarness cli = new() { ServerNamesItsApi = false };
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ This server is too old for this CLI client.", cli.StderrLines[0]);
        WebhookFixtures.AssertOnlyReads(cli);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_failed_read_of_the_active_webhooks_is_skipped(HttpStatusCode status)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, Path, _ => WorkspaceFixtures.StatusResponse(status));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(PreReadSkipped, cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
    }

    [Fact]
    public async Task A_read_without_an_answer_is_skipped_too()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, Path, _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(PreReadSkipped, cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
    }

    [Fact]
    public async Task Without_verbose_a_skipped_read_says_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.Forbid(cli, HttpMethod.Get, Path);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created,link.quarantined");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CopyWarning], cli.StderrLines);
        Assert.Equal([Added, SecretLine, HeadersLine, SymmetricLine, KeyLine, TestLine], cli.StdoutLines);
    }

    [Fact]
    public async Task Verbose_output_does_not_repeat_the_secret()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(cli.StderrLines, line => line.StartsWith("POST /api/v1/webhooks → 201", StringComparison.Ordinal));
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Without_a_signing_key_the_server_may_not_send_deliveries()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli, WebhookFixtures.CreatedObject(signingKeyId: null));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(JwksLine, cli.StdoutLines);
        Assert.DoesNotContain(cli.StdoutLines, line => line.Contains("The current key", StringComparison.Ordinal));
        Assert.Equal(
            [
                CopyWarning,
                "! The server named no signing key, so it may not be able to send deliveries; `kyberware webhooks test 1c4b7a90` shows whether it can.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_plain_http_address_is_warned_about()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli, WebhookFixtures.CreatedObject(url: "http://10.0.0.5:8080/hook"));

        int exit = await cli.RunAsync("webhooks", "add", "http://10.0.0.5:8080/hook", "--event", "attribution.created");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("! Deliveries to 10.0.0.5 go over plain HTTP, so anyone on the way can read them.", cli.StderrLines);
        Assert.StartsWith("✓ Webhook 1c4b7a90 added: ", cli.StdoutLines[0], StringComparison.Ordinal);
        Assert.EndsWith(" events go to 10.0.0.5:8080/hook.", cli.StdoutLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Link_created_and_link_updated_add_without_a_warning()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli, WebhookFixtures.CreatedObject(events: ["link.created", "link.updated"]));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "link.created,link.updated");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CopyWarning], cli.StderrLines);
        Assert.Equal(
            "✓ Webhook 1c4b7a90 added: link.created and link.updated events go to hooks.example.com/kyberware.",
            cli.StdoutLines[0]);
    }

    [Fact]
    public async Task The_test_event_needs_no_subscription()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli, WebhookFixtures.CreatedObject(events: ["webhook.test"]));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "webhook.test");

        Assert.Equal(ExitCodes.Success, exit);
        string note =
            "· webhook.test events come only from `kyberware webhooks test`, which sends one to any webhook; subscribing to them changes nothing.";
        Assert.Equal(note, cli.StdoutLines[^2]);
        Assert.Equal(TestLine, cli.StdoutLines[^1]);
        Assert.Equal("✓ Webhook 1c4b7a90 added: webhook.test events go to hooks.example.com/kyberware.", cli.StdoutLines[0]);
    }

    [Fact]
    public async Task Other_webhooks_on_the_same_address_are_named_for_rotation_at_most_three()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(
            cli,
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId),
            WebhookFixtures.WebhookObject(FourthId, "HTTPS://HOOKS.EXAMPLE.COM:443/kyberware"),
            WebhookFixtures.WebhookObject(WebhookFixtures.SameTailId, "https://hooks.example.com/other"),
            WebhookFixtures.RemovedObject(),
            WebhookFixtures.WebhookObject(FifthId),
            WebhookFixtures.WebhookObject(SixthId));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Success, exit);
        string[] rotation = cli.StdoutLines.Where(line => line.Contains("also sends events", StringComparison.Ordinal)).ToArray();
        Assert.Equal(
            [
                Rotation(WebhookFixtures.OtherShort),
                Rotation("2d5e8f17"),
                Rotation("3e6f9028"),
            ],
            rotation);
        Assert.Equal(TestLine, cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task Json_carries_the_secret_in_the_document_and_the_lines_on_standard_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created,link.quarantined", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode created = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WebhookFixtures.Secret, created["secret"]!.GetValue<string>());
        Assert.Equal(WebhookFixtures.ActiveId, created["id"]!.GetValue<string>());
        Assert.Equal(WebhookFixtures.SigningKeyId, created["signing_key_id"]!.GetValue<string>());
        Assert.Equal([Added, HeadersLine, SymmetricLine, KeyLine, TestLine], cli.StderrLines);
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
    }

    [Fact]
    public async Task Yaml_carries_the_secret_once()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(WebhookFixtures.ActiveId, cli.Stdout, StringComparison.Ordinal);
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_secret_and_the_signing_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,url,events,active,created_at,secret,signing_key_id",
                WebhookFixtures.ActiveId + "," + WebhookFixtures.Url + ",attribution.created;link.quarantined,true,2026-12-01T10:00:00.0000000+00:00,"
                    + WebhookFixtures.Secret + "," + WebhookFixtures.SigningKeyId,
            ],
            cli.StdoutLines);
        Assert.Equal(Added, cli.StderrLines[0]);
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
    }

    [Fact]
    public void The_secret_line_is_never_broken_on_a_narrow_console()
    {
        using StringWriter stdout = new(CultureInfo.InvariantCulture);
        using StringWriter stderr = new(CultureInfo.InvariantCulture);
        IAnsiConsole console = ConsoleFactory.Create(stdout, colors: false);
        console.Profile.Width = 80;
        OutputWriter writer = new(console, ConsoleFactory.Create(stderr, colors: false), OutputFormat.Table);
        string secret = WebhookFixtures.Secret + new string('A', 60);

        OneTimeSecret.Write(writer, secret, OneTimeSecret.SigningSecretLabel, OneTimeSecret.SigningSecretWarning);

        Assert.Equal(["  Signing secret  " + secret], stdout.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
        Assert.Contains("Copy the signing secret now: Kyberware shows it only this once.", stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "✗ Name the address that receives the events, for example https://hooks.example.com/kyberware.")]
    [InlineData("https://hooks.example.com/my hook", "✗ \"https://hooks.example.com/my hook\" is not a web address: it holds a space or a control character.")]
    [InlineData("ftp://hooks.example.com/kyberware", "✗ \"ftp://hooks.example.com/kyberware\" is not a web address.")]
    [InlineData("hooks.example.com/kyberware", "✗ \"hooks.example.com/kyberware\" is not a web address.")]
    [InlineData("https://user:pass@hooks.example.com/kyberware", "✗ The address holds a user name or password, which every key that may read webhooks would see.")]
    public async Task A_bad_address_is_refused_before_any_request(string url, string error)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "add", url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(error, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task An_address_longer_than_the_server_accepts_is_refused()
    {
        using CliHarness cli = new();
        string url = "https://hooks.example.com/" + new string('a', 2049 - 26);

        int exit = await cli.RunAsync("webhooks", "add", url, "--event", "attribution.created");

        Assert.Equal(2049, url.Length);
        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ The address is longer than the 2048 characters the server accepts.", "  Use a shorter address."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData(new[] { "--verbose" }, "✗ Choose the events with --event, for example --event attribution.created.")]
    [InlineData(new[] { "--event", "" }, "✗ Choose the events with --event, for example --event attribution.created.")]
    [InlineData(new[] { "--event", "attribution.created,link.deleted" }, "✗ \"link.deleted\" is not a webhook event. Use one of: attribution.created, link.created, link.updated, link.quarantined, link.released, domain.verification_failed, webhook.test.")]
    public async Task Bad_events_are_refused_before_any_request(string[] options, string error)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["webhooks", "add", WebhookFixtures.Url, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(error, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task The_address_is_checked_before_the_events()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "add", "ftp://hooks.example.com/kyberware");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ \"ftp://hooks.example.com/kyberware\" is not a web address.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task The_quota_names_the_count_of_the_active_webhooks()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject(WebhookFixtures.OtherId), WebhookFixtures.WebhookObject(FourthId));
        cli.AnswerWith(HttpMethod.Post, Path, _ => QuotaResponse());

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ The workspace already has 2 active webhooks, the most this server allows.",
                "  Remove one you no longer need with `kyberware webhooks remove <webhook>`; `kyberware webhooks list` shows them.",
            ],
            cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
    }

    [Fact]
    public async Task Without_the_count_the_quota_still_says_what_to_do()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, Path, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));
        cli.AnswerWith(HttpMethod.Post, Path, _ => QuotaResponse());

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The workspace already has as many active webhooks as this server allows.", cli.StderrLines[0]);
        Assert.DoesNotContain("tenant", cli.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("subscription", cli.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_refused_address_says_what_the_server_accepts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            Path,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                "The subscription could not be registered.",
                new Dictionary<string, string[]> { ["url"] = ["The destination must use https."] }));

        int exit = await cli.RunAsync("webhooks", "add", "http://hooks.example.com/kyberware", "--event", "attribution.created");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains(cli.StderrLines, line => line.Contains("url: The destination must use https.", StringComparison.Ordinal));
        Assert.Equal(
            "  Use an HTTPS address whose host resolves only to public addresses; the server refuses private, loopback and internal hosts.",
            cli.StderrLines[^1]);
        Assert.DoesNotContain("subscription", cli.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
    }

    [Fact]
    public async Task A_bad_request_without_field_errors_gets_the_translation()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            Path,
            _ => CliHarness.ProblemResponse(HttpStatusCode.BadRequest, "validation-failed", "The request body is not valid JSON."));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.StartsWith("✗ ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.DoesNotContain(cli.StderrLines, line => line.Contains("resolves only to public addresses", StringComparison.Ordinal));
        Assert.DoesNotContain(cli.StderrLines, line => line.Contains("may have been created", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_that_may_not_add_webhooks_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        WebhookFixtures.Forbid(cli, HttpMethod.Post, Path);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        WebhookFixtures.AssertRefused(cli, WebhookFixtures.ChangeWebhooksError, "POST " + Path);
        Assert.Empty(cli.Stdout);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
    }

    [Fact]
    public async Task A_503_is_not_sent_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.ServiceUnavailable),
            () => CliHarness.JsonResponse(HttpStatusCode.Created, WebhookFixtures.CreatedObject().ToJsonString()));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        // Only a gateway answer (502, 504) or no answer leaves it open whether the webhook was created (decision 11).
        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
        Assert.DoesNotContain(MaybeCreatedHint, cli.StderrLines);
        Assert.Empty(cli.Delays);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_request_without_an_answer_is_not_sent_again_and_the_webhook_may_exist()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        cli.AnswerWith(HttpMethod.Post, Path, _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.StartsWith("✗ Cannot reach the Kyberware server at ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Equal(MaybeCreatedHint, cli.StderrLines[^1]);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_gateway_answer_says_the_webhook_may_exist(HttpStatusCode status)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        cli.AnswerWith(HttpMethod.Post, Path, _ => WorkspaceFixtures.StatusResponse(status));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(MaybeCreatedHint, cli.StderrLines[^1]);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, Path));
    }

    [Fact]
    public async Task A_rate_limit_is_waited_out_with_the_same_key_and_body()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        cli.AnswerSequence(
            HttpMethod.Post,
            Path,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(1)),
            () => CliHarness.JsonResponse(HttpStatusCode.Created, WebhookFixtures.CreatedObject().ToJsonString()));

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, Path);
        Assert.Equal(2, posts.Count);
        Assert.Equal(WebhookFixtures.KeyOf(posts[0]), WebhookFixtures.KeyOf(posts[1]));
        Assert.Equal(posts[0].Body, posts[1].Body);
        Assert.Equal([TimeSpan.FromSeconds(1)], cli.Delays);
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
    }

    [Fact]
    public async Task Ctrl_c_during_the_request_says_the_webhook_may_exist()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerWith(HttpMethod.Post, Path, _ =>
        {
            interrupt.Cancel();
            throw new OperationCanceledException(interrupt.Token);
        });

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Cancelled, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, "✗ The command was cancelled.");
        Assert.True(error >= 0, "The cancellation is missing: " + cli.Stderr);
        Assert.Equal(MaybeCreatedHint, lines[error + 1]);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_sign_in_that_fails_before_the_request_is_reported_as_it_is()
    {
        using CliHarness cli = new();
        cli.Tokens = new FakeTokenSource
        {
            GetFailure = new CliException("Your sign-in has expired.", ExitCodes.Unauthorized, "Sign in again with `kyberware login`."),
        };
        await cli.SeedSignedInWithTokensAsync();

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(["✗ Your sign-in has expired.", "  Sign in again with `kyberware login`."], cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.DoesNotContain("may have been created", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_session_sends_its_bearer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created");

        Assert.Equal(ExitCodes.Success, exit);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
        cli.AssertSecretShownOnce(WebhookFixtures.Secret);
    }

    private static string Rotation(string shortId) =>
        "· Webhook " + shortId + " also sends events to hooks.example.com/kyberware. Once the new one works, remove the old one with"
        + " `kyberware webhooks remove " + shortId + "`.";

    private static void AnswerCreated(CliHarness cli, JsonObject? created = null) =>
        cli.Answer(HttpMethod.Post, Path, HttpStatusCode.Created, (created ?? WebhookFixtures.CreatedObject()).ToJsonString());

    private static HttpResponseMessage QuotaResponse() =>
        CliHarness.ProblemResponse(
            HttpStatusCode.Conflict,
            "quota-exceeded",
            "This tenant has the configured maximum of 20 active webhook subscriptions.");

    private static void AssertBody(string expected, CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(request.Body)), request.Body);
    }
}
