using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class LinkTestCommandTests
{
    private const string IosStoreUrl = "https://apps.apple.com/app/id123456789";

    private const string PlayStoreUrl = "https://play.google.com/store/apps/details?id=com.example.shop";

    [Theory]
    [InlineData("iphone-safari", "ios", "browser", "18.0")]
    [InlineData("iphone-instagram", "ios", "in_app_ig", "18.0")]
    [InlineData("iphone-facebook", "ios", "in_app_fb", "18.0")]
    [InlineData("iphone-tiktok", "ios", "in_app_tiktok", "18.0")]
    [InlineData("android-chrome", "android", "browser", "15")]
    [InlineData("android-instagram", "android", "in_app_ig", "15")]
    [InlineData("android-facebook", "android", "in_app_fb", "15")]
    [InlineData("android-tiktok", "android", "in_app_tiktok", "15")]
    [InlineData("desktop", "desktop", "browser", null)]
    public async Task Each_preset_sends_its_platform_channel_os_version_and_user_agent(string preset, string platform, string channel, string? os)
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerSimulation(cli);

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", preset);

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = SimulationBody(cli);
        SimulationPreset expected = Assert.IsType<SimulationPreset>(SimulationPresets.Find(preset));
        Assert.Equal(platform, (string?)body["platform"]);
        Assert.Equal(channel, (string?)body["channel"]);
        Assert.Equal(os, (string?)body["os_version"]);
        Assert.Equal(expected.UserAgent, (string?)body["user_agent"]);
        Assert.Equal(os is null ? 3 : 4, body.Count);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Options_override_the_preset_and_are_sent_normalized_without_an_idempotency_key()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerSimulation(cli);

        int exit = await cli.RunAsync(
            "links", "test", LinkFixtures.LinkId,
            "--preset", "IPHONE-SAFARI",
            "--platform", "Android",
            "--os", "14",
            "--app-version", "2.1",
            "--country", "sk",
            "--region", "bl",
            "--lang", "sk",
            "--channel", "IN_APP_IG",
            "--at", "2026-12-24T18:00",
            "--ua", "Custom/1.0",
            "--click-id", "c-1");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.SimulatePath));
        Assert.False(request.Headers.ContainsKey("Idempotency-Key"));
        JsonObject body = SimulationBody(cli);
        Assert.Equal("android", (string?)body["platform"]);
        Assert.Equal("14", (string?)body["os_version"]);
        Assert.Equal("2.1", (string?)body["app_version"]);
        Assert.Equal("SK", (string?)body["country"]);
        Assert.Equal("BL", (string?)body["region"]);
        Assert.Equal("sk", (string?)body["language"]);
        Assert.Equal("in_app_ig", (string?)body["channel"]);
        Assert.Equal("2026-12-24T18:00:00+00:00", (string?)body["at"]);
        Assert.Equal("Custom/1.0", (string?)body["user_agent"]);
        Assert.Equal("c-1", (string?)body["click_id"]);
        Assert.Equal(
            "Android · Android 14 · Instagram in-app · SK · sk · BL · app 2.1 · at 2026-12-24 18:00 · click id c-1",
            cli.DetailValue("Client"));
    }

    [Theory]
    [InlineData(new[] { "--preset", "nokia" }, "There is no preset named nokia. Presets: iphone-safari, iphone-instagram, iphone-facebook, iphone-tiktok, android-chrome, android-instagram, android-facebook, android-tiktok, desktop.")]
    [InlineData(new[] { "--platform", "windows" }, "--platform must be ios, android, desktop, other or unknown.")]
    [InlineData(new[] { "--channel", "instagram" }, "--channel must be one of: unknown, browser, crawler, in_app_fb, in_app_ig, in_app_tiktok, in_app_linkedin, in_app_snapchat, in_app_x, in_app_whatsapp, in_app_telegram, in_app_pinterest, in_app_other, app.")]
    [InlineData(new[] { "--country", "SVK" }, "--country must be a two-letter country code such as SK. Use SK.")]
    [InlineData(new[] { "--country", "S1" }, "--country must be a two-letter country code such as SK.")]
    [InlineData(new[] { "--region", "SK-BL" }, "--region must be an ISO 3166-2 region code without the country, such as BL. Use BL.")]
    [InlineData(new[] { "--region", "Bratislava Region" }, "--region must be an ISO 3166-2 region code without the country, such as BL.")]
    [InlineData(new[] { "--os-version", "beta" }, "--os-version must be a version such as 17 or 17.4.1.")]
    [InlineData(new[] { "--app-version", "latest" }, "--app-version must be a version such as 17 or 17.4.1.")]
    public async Task Values_the_server_would_silently_ignore_are_refused_before_any_request(string[] options, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["links", "test", LinkFixtures.LinkId, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_value_that_is_too_long_for_the_server_is_named()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            ToolTestSupport.SimulatePath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                "One or more fields are unusable.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["click_id"] = ["The value can have at most 128 characters."] }));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--click-id", new string('c', 129));

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ The server rejected the request because some values are not valid.",
                "  click_id: The value can have at most 128 characters.",
                "  Correct the listed values and run the command again.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task The_link_is_required_unless_presets_are_listed()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "test", "--preset", "desktop");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Name the link to test.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task Presets_are_listed_without_a_profile()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "test", "--list-presets");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Requests);
        Assert.StartsWith("Preset", cli.StdoutLines[0], StringComparison.Ordinal);
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("iphone-instagram", StringComparison.Ordinal) && line.Contains("in_app_ig", StringComparison.Ordinal));
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("desktop", StringComparison.Ordinal) && line.EndsWith('-'));
    }

    [Fact]
    public async Task Presets_are_listed_as_records_in_json()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "test", "--list-presets", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray presets = Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout));
        Assert.Equal(9, presets.Count);
        JsonObject first = Assert.IsType<JsonObject>(presets[0]);
        Assert.Equal("iphone-safari", (string?)first["name"]);
        Assert.Equal("ios", (string?)first["platform"]);
        Assert.Equal("browser", (string?)first["channel"]);
        Assert.Equal("18.0", (string?)first["os_version"]);
        Assert.NotNull(first["user_agent"]);
        Assert.False(Assert.IsType<JsonObject>(presets[8]).ContainsKey("os_version"));
    }

    [Fact]
    public async Task A_table_shows_the_result_the_trace_and_the_details_and_points_at_missing_facts()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, RoutedLink);
        AnswerSimulation(
            cli,
            LinkFixtures.Simulate(
                "default",
                "web",
                LinkFixtures.TargetUrl,
                null,
                LinkFixtures.Step(1, "ios", "not_matched", "platform", "The client is android and the rule requires ios."),
                LinkFixtures.Step(
                    2, "android-sk", "not_matched", "country", "The country of the client is unknown and the rule requires SK, CZ."),
                LinkFixtures.Step(3, "default", "matched", "default_rule")));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "android-chrome");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.ShortLink, cli.DetailValue("Link"));
        Assert.Equal("Android · Android 15 · browser", cli.DetailValue("Client"));
        Assert.Equal("redirect (302) to the web URL", cli.DetailValue("Result"));
        Assert.Equal("3 \"default\"", cli.DetailValue("Rule"));
        Assert.Contains("Trace", cli.StdoutLines);
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("1  ios", StringComparison.Ordinal) && line.Contains("✗ not matched", StringComparison.Ordinal) && line.EndsWith("The client is android and the rule requires ios.", StringComparison.Ordinal));
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("3  default", StringComparison.Ordinal) && line.Contains("✓ matched", StringComparison.Ordinal) && line.EndsWith("The default rule matches each client.", StringComparison.Ordinal));
        Assert.Equal(LinkFixtures.TargetUrl, cli.DetailValue("Web URL"));
        Assert.Null(cli.DetailValue("Store URL"));
        Assert.Equal("82", cli.DetailValue("A/B bucket"));
        Assert.Equal("aggregate only", cli.DetailValue("Consent mode"));
        Assert.Contains("· Rule 2 \"android-sk\" needs a country and the client has none; add --country SK to test it.", cli.StdoutLines);
        Assert.DoesNotContain(cli.StdoutLines, line => line.StartsWith("· Presets:", StringComparison.Ordinal));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_client_the_server_treats_it_as_unknown_and_the_presets_are_named()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerSimulation(cli);

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("{}", cli.RequestsTo(HttpMethod.Post, ToolTestSupport.SimulatePath)[0].Body);
        Assert.Equal("unknown platform", cli.DetailValue("Client"));
        Assert.Contains("· " + LinkTestCommand.NoClientMessage, cli.StdoutLines);
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("· Presets: " + SimulationPresets.Names + ".", StringComparison.Ordinal));
        Assert.Contains("--app-version, --at and --ua.", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_decision_on_desktop_shows_the_store_page_and_no_web_url()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, RoutedLink);
        AnswerSimulation(cli, LinkFixtures.Simulate("ios", "web", LinkFixtures.TargetUrl, IosStoreUrl, LinkFixtures.Step(1, "ios", "matched", "conditions_met")));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--platform", "desktop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("redirect (302) to the store page " + IosStoreUrl, cli.DetailValue("Result"));
        Assert.Equal("1 \"ios\"", cli.DetailValue("Rule"));
        Assert.Null(cli.DetailValue("Web URL"));
        Assert.Equal(IosStoreUrl, cli.DetailValue("Store URL"));
    }

    [Fact]
    public async Task An_app_only_interstitial_falls_back_to_the_web_url()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, link => link["routing_rules"] = new JsonArray(
            new JsonObject
            {
                ["id"] = "app",
                ["when"] = new JsonObject { ["platform"] = new JsonArray((JsonNode?)"ios") },
                ["then"] = new JsonObject { ["action"] = "app_only", ["deeplink_path"] = "/autumn" },
            },
            LinkFixtures.DefaultRule()));
        AnswerSimulation(cli, LinkFixtures.Simulate("app", "interstitial", LinkFixtures.TargetUrl, null, LinkFixtures.Step(1, "app", "matched", "conditions_met")));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "iphone-safari");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("interstitial page (200): open the app, otherwise the web URL", cli.DetailValue("Result"));
        Assert.Equal(LinkFixtures.TargetUrl, cli.DetailValue("Web URL"));
    }

    [Fact]
    public async Task A_blocked_client_gets_410()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerSimulation(cli, LinkFixtures.Simulate("default", "blocked", null, null, LinkFixtures.Step(1, "default", "matched", "default_rule")));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "desktop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("blocked: the edge answers 410 Gone", cli.DetailValue("Result"));
        Assert.Null(cli.DetailValue("Web URL"));
    }

    [Fact]
    public async Task A_crawler_and_a_trace_that_contradicts_the_decision_are_warned_about()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, RoutedLink);
        AnswerSimulation(
            cli,
            LinkFixtures.Simulate(
                "android-sk",
                "web",
                LinkFixtures.TargetUrl,
                null,
                LinkFixtures.Step(1, "ios", "not_matched", "platform", "The client is android and the rule requires ios."),
                LinkFixtures.Step(2, "android-sk", "not_matched", "country", "The country of the client is SK and the rule requires SK, CZ."),
                LinkFixtures.Step(3, "default", "matched", "default_rule")));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--platform", "android", "--country", "SK", "--channel", "crawler");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("! " + LinkTestCommand.CrawlerWarning, cli.StderrLines);
        Assert.Contains("! The server's trace disagrees with its decision; the decision (rule 2) is what the edge does.", cli.StderrLines);
        Assert.Equal("2 \"android-sk\"", cli.DetailValue("Rule"));
        Assert.DoesNotContain(cli.StdoutLines, line => line.Contains("needs a country", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_link_without_rules_says_so_in_place_of_the_trace()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, link => link["routing_rules"] = new JsonArray());
        AnswerSimulation(cli, LinkFixtures.Simulate(matchedRuleId: null, "not_found", url: null));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "desktop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("not found (404)", cli.DetailValue("Result"));
        Assert.Equal("none", cli.DetailValue("Rule"));
        int heading = Array.IndexOf(cli.StdoutLines, "Trace");
        Assert.Equal("  This link has no routing rules, so it answers 404.", cli.StdoutLines[heading + 1]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task When_no_rule_matches_no_rule_is_named()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, link => (link["routing_rules"] as JsonArray)?[0]?["when"] = new JsonObject());
        AnswerSimulation(
            cli,
            LinkFixtures.Simulate(
                matchedRuleId: null,
                "not_found",
                url: null,
                storeUrl: null,
                LinkFixtures.Step(1, "default", "not_matched", "language", "The language of the client is unknown and the rule requires de.")));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "desktop", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? result = JsonNode.Parse(cli.Stdout)?["result"];
        Assert.Equal("not_found", (string?)result?["decision"]);
        Assert.Null(result?["matched_rule_id"]);
        Assert.Equal("language", (string?)result?["trace"]?[0]?["reason"]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task The_sentences_of_an_older_server_are_not_shown_as_an_empty_trace()
    {
        // Until 1.0.0-a3, the trace was a list of sentences.
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerSimulation(
            cli,
            """{"matched_rule_id":"default","decision":"web","consent_mode":"full","trace":["Rule 1 \"default\" is the default rule, so it matches every client."]}""");

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "desktop");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.EndsWith("with a response this version of the CLI cannot read.", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.EndsWith("that the CLI matches the server version.", cli.StderrLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_archived_link_on_a_switched_off_domain_is_simulated_with_warnings()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, link => link["is_active"] = false, domainActive: false);
        AnswerSimulation(cli);

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "desktop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(
            "! The link is archived, so the edge answers 404 to every client. The simulation evaluates the rules as if the link were live.",
            cli.StderrLines);
        Assert.Contains("! The domain go.example.com is switched off, so the edge answers 404 for this link.", cli.StderrLines);
    }

    [Fact]
    public async Task Json_holds_the_link_the_request_and_the_answer_as_it_came()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, link => link["is_active"] = false);
        AnswerSimulation(cli);

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "android-chrome", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject document = Assert.IsType<JsonObject>(JsonNode.Parse(cli.Stdout));
        Assert.Equal(LinkFixtures.LinkId, (string?)document["link_id"]);
        Assert.Equal(LinkFixtures.ShortUrl, (string?)document["short_url"]);
        Assert.Equal("archived", (string?)document["link_status"]);
        Assert.Equal("android-chrome", (string?)document["preset"]);
        Assert.Equal("android", (string?)document["request"]?["platform"]);
        Assert.Equal("default", (string?)document["result"]?["matched_rule_id"]);
        Assert.Equal(82, (int?)document["result"]?["ab_bucket"]);
        Assert.Equal(
            """[{"rule_number":1,"rule_id":"default","result":"matched","reason":"default_rule"}]""",
            document["result"]?["trace"]?.ToJsonString());
        Assert.Contains(cli.StderrLines, line => line.StartsWith("! The link is archived", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Csv_holds_one_record_per_rule_with_the_values_of_the_api()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, RoutedLink);
        AnswerSimulation(
            cli,
            LinkFixtures.Simulate(
                "android-sk",
                "store_android",
                LinkFixtures.TargetUrl,
                PlayStoreUrl,
                LinkFixtures.Step(1, "ios", "not_matched", "platform", "The client is android and the rule requires ios."),
                LinkFixtures.Step(2, "android-sk", "matched", "conditions_met"),
                LinkFixtures.Step(3, "default", "not_evaluated", "earlier_rule_matched")));

        int exit = await cli.RunAsync("links", "test", LinkFixtures.LinkId, "--preset", "android-chrome", "--country", "SK", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[]
            {
                "rule_number,rule_id,result,reason,detail",
                "1,ios,not_matched,platform,The client is android and the rule requires ios.",
                "2,android-sk,matched,conditions_met,",
                "3,default,not_evaluated,earlier_rule_matched,",
            },
            cli.StdoutLines);
    }

    [Fact]
    public async Task The_link_can_be_named_by_its_slug()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, ToolTestSupport.LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        ToolTestSupport.AnswerDomains(cli);
        AnswerSimulation(cli);

        int exit = await cli.RunAsync("links", "test", LinkFixtures.Slug, "--preset", "desktop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.SimulatePath));
    }

    private static void RoutedLink(JsonObject link) =>
        link["routing_rules"] = new JsonArray(
            new JsonObject
            {
                ["id"] = "ios",
                ["when"] = new JsonObject { ["platform"] = new JsonArray((JsonNode?)"ios") },
                ["then"] = new JsonObject { ["action"] = "app_or_store", ["store_url"] = IosStoreUrl },
            },
            new JsonObject
            {
                ["id"] = "android-sk",
                ["when"] = new JsonObject
                {
                    ["platform"] = new JsonArray((JsonNode?)"android"),
                    ["country"] = new JsonArray((JsonNode?)"SK", (JsonNode?)"CZ"),
                },
                ["then"] = new JsonObject { ["action"] = "app_or_store", ["store_url"] = PlayStoreUrl },
            },
            LinkFixtures.DefaultRule());

    private static void AnswerSimulation(CliHarness cli, string? answer = null) =>
        cli.Answer(
            HttpMethod.Post,
            ToolTestSupport.SimulatePath,
            HttpStatusCode.OK,
            answer ?? LinkFixtures.Simulate(
                "default",
                "web",
                LinkFixtures.TargetUrl,
                null,
                LinkFixtures.Step(1, "default", "matched", "default_rule")));

    private static JsonObject SimulationBody(CliHarness cli)
    {
        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.SimulatePath));
        return Assert.IsType<JsonObject>(JsonNode.Parse(request.Body!));
    }
}
