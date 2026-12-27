using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Rules;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands.Links.Rules;

public sealed class RuleAddTests
{
    [Fact]
    public async Task A_rule_goes_right_before_the_default_rule_with_an_id_made_from_its_conditions()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync(
            "links", "rules", "add", "autumn", "--platform", "android", "--country", "sk,CZ", "--then", "app-or-store",
            "--store-url", RuleCommandSupport.PlayStore);

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = RuleCommandSupport.PatchBody(cli);
        Assert.Equal(new[] { "ios", "android-sk", "android-sk-cz", "default" }, RuleCommandSupport.RuleIds(body));
        JsonNode expected = JsonNode.Parse(
            """
            {"id":"android-sk-cz","when":{"platform":["android"],"country":["SK","CZ"]},
             "then":{"action":"app_or_store","store_url":"https://play.google.com/store/apps/details?id=com.example.shop","interstitial":"auto"}}
            """)!;
        Assert.True(RuleCommandSupport.SameJson(expected, RuleCommandSupport.SentRule(body, "android-sk-cz")));
        Assert.Equal("Rule \"android-sk-cz\" added through the CLI.", RuleCommandSupport.Note(body));
        Assert.True(Guid.TryParseExact(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)[0].Headers["Idempotency-Key"], "D", out _));

        string[] lines = cli.StdoutLines;
        Assert.Equal("✓ Rule \"android-sk-cz\" added as rule 3 of 4, now version 4.", lines[0]);
        Assert.Contains("Routing", lines);
        Assert.Contains(
            "  3. platform android · country SK, CZ → app or store " + RuleCommandSupport.PlayStore,
            lines);
        Assert.Equal("· Check it: `kyberware links test autumn --preset android-chrome --country SK`", lines[^1]);
        Assert.Empty(cli.Stderr);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, RuleCommandSupport.AppsPath));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_condition_that_this_client_does_not_know_is_sent_back()
    {
        // A server that knows the condition stores it again. A different one refuses it, and the user sees which condition it is.
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(
            cli,
            RuleCommandSupport.Link(new JsonArray(
                RuleCommandSupport.Rule("later", new JsonObject { ["weather"] = new JsonArray((JsonNode?)"rain") }, new JsonObject { ["action"] = "block" }),
                LinkFixtures.DefaultRule())));
        cli.AnswerWith(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                errors: new Dictionary<string, string[]> { ["routing_rules[0].when.weather"] = [KyberwareJson.UnknownMember] }));

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "ios", "--then", "block");

        JsonObject body = RuleCommandSupport.PatchBody(cli);
        Assert.True(RuleCommandSupport.SameJson(
            JsonNode.Parse("""{"weather":["rain"]}"""), RuleCommandSupport.SentRule(body, "later")["when"]));
        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains(cli.StderrLines, line => line.Contains("weather", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(new[] { "--position", "1" }, new[] { "android-de", "ios", "android-sk", "default" })]
    [InlineData(new[] { "--position", "3" }, new[] { "ios", "android-sk", "android-de", "default" })]
    [InlineData(new[] { "--before", "android-sk" }, new[] { "ios", "android-de", "android-sk", "default" })]
    [InlineData(new[] { "--after", "ios" }, new[] { "ios", "android-de", "android-sk", "default" })]
    [InlineData(new[] { "--before", "default" }, new[] { "ios", "android-sk", "android-de", "default" })]
    public async Task The_position_options_place_the_rule(string[] place, string[] expected)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync(
            [.. new[] { "links", "rules", "add", "autumn", "--platform", "android", "--country", "DE", "--then", "web", "--url", "https://shop.example.com/de" }, .. place]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(expected, RuleCommandSupport.RuleIds(RuleCommandSupport.PatchBody(cli)));
    }

    [Theory]
    [InlineData(new[] { "--position", "4" }, "✗ Position 4 is after the default rule, which must stay last. Use a position from 1 to 3.")]
    [InlineData(new[] { "--after", "default" }, "✗ Position 4 is after the default rule, which must stay last. Use a position from 1 to 3.")]
    [InlineData(new[] { "--position", "0" }, "✗ Position 0 is not a rule position. Use a position from 1 to 3.")]
    [InlineData(new[] { "--position", "1", "--after", "ios" }, "✗ Use either --position or --after, not both.")]
    [InlineData(new[] { "--before", "ios", "--after", "ios" }, "✗ Use either --before or --after, not both.")]
    [InlineData(new[] { "--id", "ios" }, "✗ The link already has a rule with the id ios.")]
    public async Task Positions_after_the_default_rule_and_taken_ids_are_usage_errors(string[] options, string message)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync(
            [.. new[] { "links", "rules", "add", "autumn", "--platform", "android", "--then", "web", "--url", "https://shop.example.com/a" }, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_taken_id_names_the_command_that_lists_the_ids()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--id", "ios", "--platform", "ios", "--then", "block");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            new[] { "✗ The link already has a rule with the id ios.", "  `kyberware links rules show autumn` lists the ids." },
            cli.StderrLines);
    }

    [Fact]
    public async Task An_unknown_rule_for_before_is_not_found()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "ios", "--then", "block", "--before", "IOS");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            new[] { "✗ The link has no rule with the id IOS.", "  `kyberware links rules show autumn` lists the ids." },
            cli.StderrLines);
    }

    [Fact]
    public async Task A_rule_without_conditions_is_refused_as_a_second_default_rule()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--then", "web", "--url", "https://shop.example.com/b");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            "✗ A rule without conditions is the default rule, and the link already has one. Change the default rule with `kyberware links rules edit autumn`.",
            cli.StderrLines[0]);
    }

    [Fact]
    public async Task Then_is_required()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "ios");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("--then", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData(new[] { "--platform", "windows" }, "✗ --platform must be ios, android, desktop, other or unknown.")]
    [InlineData(new[] { "--country", "CZE" }, "✗ --country takes two-letter country codes such as SK or SK,CZ. Use CZ.")]
    [InlineData(new[] { "--language", "english" }, "✗ --language takes language codes such as en or sk.")]
    [InlineData(new[] { "--region", "" }, "✗ --region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.")]
    [InlineData(new[] { "--region", "SK-BL" }, "✗ --region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI. Use BL.")]
    [InlineData(new[] { "--os-version", ">=x" }, "✗ --os-version takes bounds such as >=17 or >=17,<18.2.")]
    [InlineData(new[] { "--hours", "25" }, "✗ --hours takes UTC hours from 0 to 23, for example 9-17 or 8,12,18.")]
    [InlineData(new[] { "--days", "funday" }, "✗ --days takes days such as mon-fri or sat,sun (or 0-6, where 0 is Sunday).")]
    [InlineData(new[] { "--ab", "B" }, "✗ --ab needs variant=percent, for example --ab B=30.")]
    [InlineData(new[] { "--from", "2026-12-24T18:00" }, "✗ --from needs the time with its UTC offset, for example 2026-12-24T18:00:00Z. A date alone means 00:00 UTC.")]
    [InlineData(new[] { "--to", "tomorrow" }, "✗ --to needs the time with its UTC offset, for example 2026-12-24T18:00:00Z. A date alone means 00:00 UTC.")]
    public async Task Condition_values_are_checked_before_any_request(string[] condition, string message)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync([.. new[] { "links", "rules", "add", "autumn", "--then", "block" }, .. condition]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("fly", "✗ --then must be web, app-or-store, store-only, app-only or block.")]
    public async Task An_unknown_action_is_a_usage_error(string action, string message)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "ios", "--then", action);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Every_condition_option_becomes_its_wire_member()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync(
            "links", "rules", "add", "autumn", "--id", "promo",
            "--platform", "iOS,android", "--country", "sk", "--region", "bl", "--lang", "sk-SK,cs",
            "--channel", "in_app_ig", "--os", ">=17,<18.2", "--app-version", "2.1", "--from", "2026-12-24",
            "--to", "2026-12-31T18:00:00+01:00", "--hours", "9-11,17", "--days", "mon-wed", "--ab", "B=30", "--ab", "C=20%",
            "--then", "app_only", "--deeplink-path", "/promo", "--interstitial", "never", "--referrer-template", "utm_source={source}");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode rule = RuleCommandSupport.SentRule(RuleCommandSupport.PatchBody(cli), "promo");
        JsonNode when = rule["when"]!;
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""["ios","android"]"""), when["platform"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""["SK"]"""), when["country"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""["BL"]"""), when["region"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""["sk","cs"]"""), when["language"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""["in_app_ig"]"""), when["channel"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""{"gte":"17","lt":"18.2"}"""), when["os_version"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""{"eq":"2.1"}"""), when["app_version"]));
        JsonNode window = when["time_window"]!;
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.Parse(window["from"]!.GetValue<string>(), CultureInfo.InvariantCulture));
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero), DateTimeOffset.Parse(window["to"]!.GetValue<string>(), CultureInfo.InvariantCulture));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("[9,10,11,17]"), window["hours_utc"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("[1,2,3]"), window["days_of_week_utc"]));
        Assert.True(RuleCommandSupport.SameJson(JsonNode.Parse("""[{"variant":"B","percent":30},{"variant":"C","percent":20}]"""), when["ab"]));
        Assert.True(RuleCommandSupport.SameJson(
            JsonNode.Parse("""{"action":"app_only","deeplink_path":"/promo","referrer_template":"utm_source={source}","interstitial":"never"}"""),
            rule["then"]));
        Assert.Contains("· Check it: `kyberware links test autumn --preset iphone-instagram --country SK --language sk --region BL`", cli.StdoutLines);
    }

    [Fact]
    public async Task App_takes_the_store_page_of_the_registered_app()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Answer(HttpMethod.Get, RuleCommandSupport.AppsPath, HttpStatusCode.OK, LinkFixtures.Apps(LinkFixtures.AppObject()));

        int exit = await cli.RunAsync(
            "links", "rules", "add", "autumn", "--platform", "ios", "--country", "SK", "--then", "app-or-store", "--app", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode rule = RuleCommandSupport.SentRule(RuleCommandSupport.PatchBody(cli), "ios-sk");
        Assert.Equal(RuleCommandSupport.IosStore, rule["then"]!["store_url"]!.GetValue<string>());
        Assert.DoesNotContain(cli.StdoutLines, line => line.StartsWith("· The store URL comes from", StringComparison.Ordinal));
    }

    [Fact]
    public async Task App_and_store_url_exclude_each_other()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync(
            "links", "rules", "add", "autumn", "--platform", "ios", "--then", "app-or-store", "--app", "com.example.shop",
            "--store-url", RuleCommandSupport.IosStore);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Use either --store-url or --app, not both.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task The_only_app_of_the_rules_platform_gives_the_store_url()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Answer(
            HttpMethod.Get,
            RuleCommandSupport.AppsPath,
            HttpStatusCode.OK,
            LinkFixtures.Apps(
                LinkFixtures.AppObject(),
                LinkFixtures.AppObject("android", id: LinkFixtures.AndroidAppId, storeId: null)));

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "android", "--country", "AT", "--then", "store-only");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode rule = RuleCommandSupport.SentRule(RuleCommandSupport.PatchBody(cli), "android-at");
        Assert.Equal(RuleCommandSupport.PlayStore, rule["then"]!["store_url"]!.GetValue<string>());
        Assert.Equal("store_only", rule["then"]!["action"]!.GetValue<string>());
        Assert.Contains("· The store URL comes from the app com.example.shop (android).", cli.StdoutLines);
    }

    [Fact]
    public async Task A_missing_store_url_lists_the_registered_apps()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        cli.Answer(
            HttpMethod.Get,
            RuleCommandSupport.AppsPath,
            HttpStatusCode.OK,
            LinkFixtures.Apps(
                LinkFixtures.AppObject(),
                LinkFixtures.AppObject(bundleId: "com.example.other", id: LinkFixtures.AndroidAppId)));

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "ios", "--country", "SK", "--then", "app-or-store");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            new[]
            {
                "✗ The rule is not valid:",
                "  Rule 3 \"ios-sk\" · then.store_url: The \"app_or_store\" and \"store_only\" actions require an absolute http or https store_url.",
                "  Add --store-url <url> or --app <bundle id>. Registered apps: com.example.shop, com.example.other.",
            },
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_missing_store_url_without_the_apps_scope_gives_the_plain_hint()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        cli.AnswerStatus(RuleCommandSupport.AppsPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "ios", "--country", "SK", "--then", "store-only");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("  Add --store-url <url> or --app <bundle id>.", cli.StderrLines[^1]);
    }

    [Fact]
    public async Task Advice_looks_at_the_new_rule_only()
    {
        using CliHarness cli = new();
        JsonArray rules = RuleCommandSupport.ThreeRules();
        rules[1]!["when"]!["language"] = new JsonArray((JsonNode?)"sk-SK");
        await RuleCommandSupport.SeedLinkAsync(cli, RuleCommandSupport.Link(rules));
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "desktop", "--then", "block");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.StderrLines);
        Assert.Equal(new[] { "ios", "android-sk", "desktop", "default" }, RuleCommandSupport.RuleIds(RuleCommandSupport.PatchBody(cli)));
    }

    [Fact]
    public async Task An_invalid_stored_rule_stops_the_save_as_the_server_checks_every_rule()
    {
        using CliHarness cli = new();
        JsonArray rules = RuleCommandSupport.ThreeRules();
        rules[1]!["when"]!["country"] = new JsonArray((JsonNode?)"CZE");
        await RuleCommandSupport.SeedLinkAsync(cli, RuleCommandSupport.Link(rules));

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "desktop", "--then", "block");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains(
            "  Rule 2 \"android-sk\" · when.country[0]: \"CZE\" is not an ISO 3166-1 alpha-2 country code such as \"SK\". Use CZ.",
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_write_conflict_inserts_into_the_rules_read_again_and_makes_the_id_again()
    {
        using CliHarness cli = new();
        JsonArray fresh = RuleCommandSupport.ThreeRules();
        fresh.Insert(
            2,
            RuleCommandSupport.Rule(
                "desktop",
                new JsonObject { ["platform"] = new JsonArray((JsonNode?)"desktop") },
                new JsonObject { ["action"] = "web", ["url"] = "https://shop.example.com/desktop" }));
        await RuleCommandSupport.SeedLinkAsync(cli, byId: RuleCommandSupport.Link(fresh, version: 5));
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"),
            () => RuleCommandSupport.Echo(cli, 6));

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "desktop", "--then", "block");

        Assert.Equal(ExitCodes.Success, exit);
        List<JsonObject> bodies = RuleCommandSupport.PatchBodies(cli);
        Assert.Equal(2, bodies.Count);
        Assert.Equal(new[] { "ios", "android-sk", "desktop", "default" }, RuleCommandSupport.RuleIds(bodies[0]));
        Assert.Equal(new[] { "ios", "android-sk", "desktop", "desktop-2", "default" }, RuleCommandSupport.RuleIds(bodies[1]));
        Assert.Equal("Rule \"desktop-2\" added through the CLI.", RuleCommandSupport.Note(bodies[1]));
        List<CapturedRequest> patches = cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath);
        Assert.NotEqual(patches[0].Headers["Idempotency-Key"], patches[1].Headers["Idempotency-Key"]);
        Assert.Equal("✓ Rule \"desktop-2\" added as rule 4 of 5, now version 6.", cli.StdoutLines[0]);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task A_given_id_taken_meanwhile_stops_the_retry()
    {
        using CliHarness cli = new();
        JsonArray fresh = RuleCommandSupport.ThreeRules();
        fresh.Insert(
            2,
            RuleCommandSupport.Rule(
                "kiosk",
                new JsonObject { ["platform"] = new JsonArray((JsonNode?)"desktop") },
                new JsonObject { ["action"] = "block" }));
        await RuleCommandSupport.SeedLinkAsync(cli, byId: RuleCommandSupport.Link(fresh, version: 5));
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"));

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--id", "kiosk", "--platform", "desktop", "--then", "block");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ The link already has a rule with the id kiosk.", cli.StderrLines[0]);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Json_prints_the_link_the_server_returned()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli, version: 9);

        int exit = await cli.RunAsync("links", "rules", "add", "autumn", "--platform", "desktop", "--then", "block", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode link = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(9, link["version"]!.GetValue<int>());
        Assert.Equal(4, link["routing_rules"]!.AsArray().Count);
        Assert.Contains("✓ Rule \"desktop\" added as rule 3 of 4, now version 9.", cli.StderrLines);
    }

    [Fact]
    public void Insert_generates_the_next_free_id()
    {
        RoutingRule existing = new()
        {
            Id = "desktop",
            When = new RuleCondition { Platform = ["desktop"] },
            Then = new RuleAction { Action = RoutingActionKind.Block },
        };
        RoutingRule fallback = new() { Id = "default", Then = new RuleAction { Action = RoutingActionKind.Web, Url = LinkFixtures.TargetUrl } };

        (int index, string id, List<RoutingRule> rules) = RuleAddCommand.Insert(
            new[] { existing, fallback },
            null,
            new RuleCondition { Platform = ["desktop"] },
            new RuleAction { Action = RoutingActionKind.Block },
            (null, null, null),
            "autumn");

        Assert.Equal(1, index);
        Assert.Equal("desktop-2", id);
        Assert.Equal(3, rules.Count);
    }
}
