using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links;

public sealed class LinkCreateTests
{
    private const string LinksPath = "/api/v1/links";

    private const string DomainsPath = "/api/v1/domains";

    private const string AppsPath = "/api/v1/apps";

    private const string TemplatesPath = "/api/v1/campaigns";

    private const string IosStoreUrl = "https://apps.apple.com/app/id123456789";

    [Fact]
    public async Task The_request_carries_exactly_the_given_values_and_a_fresh_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync(
            "links", "create", LinkFixtures.TargetUrl,
            "--slug", "autumn",
            "--title", "Autumn sale",
            "--description", "Autumn campaign",
            "--deeplink-path", "/campaign/autumn",
            "--tag", "q4", "--tag", "sale",
            "--utm", "utm_content=hero", "--utm-source", "newsletter",
            "--starts-at", "2026-12-24T18:00",
            "--expires-at", "2026-12-31T23:00:00Z",
            "--expired-url", "https://shop.example.com/",
            "--og-title", "Autumn", "--og-image", "https://cdn.example.com/autumn.png",
            "--inactive");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath));
        JsonNode expected = JsonNode.Parse(
            """
            {"domain_id":"0193a7c2-0000-7000-8000-00000000d001","slug":"autumn","title":"Autumn sale","description":"Autumn campaign",
             "target_url":"https://shop.example.com/autumn","deeplink_path":"/campaign/autumn","routing_rules":[],
             "og":{"title":"Autumn","image_url":"https://cdn.example.com/autumn.png"},"utm":{"utm_content":"hero","utm_source":"newsletter"},
             "tags":["q4","sale"],"starts_at":"2026-12-24T18:00:00+00:00","expires_at":"2026-12-31T23:00:00+00:00",
             "expired_url":"https://shop.example.com/","is_active":false}
            """)!;
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(post.Body!)), post.Body);
        Assert.True(Guid.TryParseExact(post.Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(
            [
                "✓ Link created: go.example.com/autumn",
                "",
                "Routing",
                "  1. everyone → web https://shop.example.com/autumn",
                "· Next: kyberware links test autumn · kyberware links qr autumn -o autumn.png",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Without_options_the_body_holds_the_defaults()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            """{"domain_id":"0193a7c2-0000-7000-8000-00000000d001","target_url":"https://shop.example.com/autumn","routing_rules":[],"utm":{},"tags":[],"is_active":true}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body);
    }

    [Fact]
    public async Task A_domain_id_is_used_without_a_lookup_and_the_hints_name_the_short_link()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--domain", LinkFixtures.OtherDomainId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, DomainsPath));
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body!)!;
        Assert.Equal(LinkFixtures.OtherDomainId, body["domain_id"]!.GetValue<string>());
        Assert.Equal(
            "· Next: kyberware links test go.example.com/autumn · kyberware links qr go.example.com/autumn -o autumn.png",
            cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_domain_id_that_the_server_does_not_know_is_not_found_as_an_unknown_host_is()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Post,
            LinksPath,
            HttpStatusCode.BadRequest,
            """
            {"type":"https://kyberware.net/problems/validation-failed","title":"The request failed validation.","status":400,
             "errors":{"domain_id":["The domain does not exist."]},"trace_id":"0HNR43J3PJ8PK"}
            """,
            "application/problem+json");

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--domain", LinkFixtures.OtherDomainId);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ There is no domain with the id " + LinkFixtures.OtherDomainId + ".", "  `kyberware domains list` shows the domains."],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_host_is_looked_up()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(LinkFixtures.DomainObject(), LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false)));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--domain", LinkFixtures.OtherHost);

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body!)!;
        Assert.Equal(LinkFixtures.OtherDomainId, body["domain_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Several_domains_make_the_hints_name_the_short_link()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(LinkFixtures.DomainObject(), LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false)));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "· Next: kyberware links test go.example.com/autumn · kyberware links qr go.example.com/autumn -o autumn.png",
            cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_slug_that_is_a_windows_device_name_gets_another_file_name_in_the_hint()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.Answer(HttpMethod.Post, LinksPath, HttpStatusCode.Created, LinkFixtures.Link(slug: "con"));

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--slug", "con");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· Next: kyberware links test con · kyberware links qr con -o qr-con.png", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_key_without_domains_read_gets_the_scope_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerStatus(DomainsPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal("✗ This API key lacks the domains:read scope, which the CLI needs to look up the link domain.", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, LinksPath));
    }

    [Fact]
    public async Task A_switched_off_domain_warns_and_the_link_is_still_created()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject(isActive: false)));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! The domain go.example.com is switched off, so the link will not answer until the domain is switched on."],
            cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath));
    }

    [Fact]
    public async Task A_domain_waiting_for_its_dns_record_names_the_verify_command()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, WorkspaceFixtures.Domains(WorkspaceFixtures.PendingDomainObject()));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! The domain go.example.com is waiting for its DNS TXT record, so the link will not answer until"
                    + " `kyberware domains verify go.example.com` succeeds.",
            ],
            cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath));
    }

    [Fact]
    public async Task An_active_domain_whose_ownership_is_not_verified_does_not_warn()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            WorkspaceFixtures.Domains(WorkspaceFixtures.PendingDomainObject(isActive: true)));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_template_may_supply_the_target()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.Answer(HttpMethod.Get, TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", "--template", "Autumn", "--tag", "q4");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body!)!;
        Assert.Equal(string.Empty, body["target_url"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.TemplateId, body["campaign_id"]!.GetValue<string>());
        Assert.Empty(body["routing_rules"]!.AsArray());
        Assert.Equal("q4", Assert.Single(body["tags"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public async Task Apps_become_rules_before_the_default_rule_and_an_unpaired_app_warns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.Answer(
            HttpMethod.Get,
            AppsPath,
            HttpStatusCode.OK,
            LinkFixtures.Apps(
                LinkFixtures.AppObject(domainId: LinkFixtures.OtherDomainId),
                LinkFixtures.AppObject("android", id: LinkFixtures.AndroidAppId, storeId: null)));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--app", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray rules = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body!)!["routing_rules"]!.AsArray();
        Assert.Equal(new[] { "app-ios", "app-android", "default" }, rules.Select(rule => rule!["id"]!.GetValue<string>()).ToArray());
        Assert.Equal("ios", rules[0]!["when"]!["platform"]![0]!.GetValue<string>());
        Assert.Equal("app_or_store", rules[0]!["then"]!["action"]!.GetValue<string>());
        Assert.Equal(IosStoreUrl, rules[0]!["then"]!["store_url"]!.GetValue<string>());
        Assert.Equal(
            "https://play.google.com/store/apps/details?id=com.example.shop",
            rules[1]!["then"]!["store_url"]!.GetValue<string>());
        Assert.Null(rules[2]!["when"]);
        Assert.Equal("web", rules[2]!["then"]!["action"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.TargetUrl, rules[2]!["then"]!["url"]!.GetValue<string>());
        Assert.Equal(
            [
                "! App com.example.shop (ios) is not paired with go.example.com, so that domain does not open it. Pair them with"
                    + " `kyberware apps edit ios:com.example.shop --add-domain go.example.com`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task The_pairing_hint_names_an_app_whose_bundle_id_is_not_a_bundle_id_by_its_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.Answer(
            HttpMethod.Get,
            WorkspaceFixtures.AppPath(WorkspaceFixtures.InjectionAppId),
            HttpStatusCode.OK,
            WorkspaceFixtures.InjectionAppObject(domainIds: [WorkspaceFixtures.OtherDomainId]).ToJsonString());
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--app", WorkspaceFixtures.InjectionAppId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! App " + WorkspaceFixtures.InjectionBundleRevealed + " (ios) is not paired with go.example.com, so that domain does not"
                    + " open it. Pair them with `kyberware apps edit " + WorkspaceFixtures.InjectionAppId + " --add-domain go.example.com`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task App_rules_end_with_the_default_rule_to_the_target()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.Answer(HttpMethod.Get, AppsPath, HttpStatusCode.OK, LinkFixtures.Apps(LinkFixtures.AppObject()));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--app", "ios:com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray rules = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body!)!["routing_rules"]!.AsArray();
        Assert.Equal(new[] { "app-ios", "default" }, rules.Select(rule => rule!["id"]!.GetValue<string>()).ToArray());
        Assert.Null(rules[1]!["when"]);
        Assert.Equal("web", rules[1]!["then"]!["action"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.TargetUrl, rules[1]!["then"]!["url"]!.GetValue<string>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Apps_take_the_target_of_the_template_and_warn_that_its_rules_are_not_used()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        JsonObject template = LinkFixtures.TemplateObject();
        template["target_url"] = "https://shop.example.com/template";
        template["routing_rules"] = new JsonArray(LinkFixtures.DefaultRule("https://shop.example.com/template"));
        cli.Answer(HttpMethod.Get, TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(template));
        cli.Answer(HttpMethod.Get, AppsPath, HttpStatusCode.OK, LinkFixtures.Apps(LinkFixtures.AppObject()));
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", "--template", "Autumn", "--app", "ios:com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body!)!;
        Assert.Equal(string.Empty, body["target_url"]!.GetValue<string>());
        JsonArray rules = body["routing_rules"]!.AsArray();
        Assert.Equal(new[] { "app-ios", "default" }, rules.Select(rule => rule!["id"]!.GetValue<string>()).ToArray());
        Assert.Equal("https://shop.example.com/template", rules[1]!["then"]!["url"]!.GetValue<string>());
        Assert.Equal(["! The rules of template \"Autumn\" are not used, because --app sets the link's rules."], cli.StderrLines);
    }

    [Fact]
    public async Task Apps_without_any_target_are_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.Answer(HttpMethod.Get, TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("links", "create", "--template", "Autumn", "--app", "com.example.shop");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --app needs a target URL, because the last rule sends every other client there.", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, LinksPath));
    }

    [Fact]
    public async Task A_rules_file_is_sent_and_its_advice_is_printed()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        AnswerCreated(cli);
        string path = cli.WriteFile(
            "rules.yaml",
            """
            rules:
              - id: ios
                when:
                  platform: [ios]
                  language: [sk-SK]
                then:
                  action: app_or_store
                  store_url: https://apps.apple.com/app/id123456789
              - id: default
                then:
                  action: web
                  url: https://shop.example.com/autumn
            """);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--rules-file", path);

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray rules = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath)).Body!)!["routing_rules"]!.AsArray();
        Assert.Equal(new[] { "ios", "default" }, rules.Select(rule => rule!["id"]!.GetValue<string>()).ToArray());
        Assert.Equal("app_or_store", rules[0]!["then"]!["action"]!.GetValue<string>());
        Assert.Equal(IosStoreUrl, rules[0]!["then"]!["store_url"]!.GetValue<string>());
        string advice = Assert.Single(cli.StderrLines);
        Assert.StartsWith("! Rule 1 \"ios\"", advice, StringComparison.Ordinal);
        Assert.Contains("sk-SK", advice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rules_file_with_problems_exits_with_invalid_data()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        string path = cli.WriteFile(
            "rules.yaml",
            """
            rules:
              - id: phone
                when:
                  platform: [iphone]
                then:
                  action: web
                  url: https://shop.example.com/phone
              - id: default
                then:
                  action: web
                  url: https://shop.example.com/autumn
            """);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--rules-file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The rules in " + path + " are not valid:", cli.StderrLines[0]);
        Assert.Contains(cli.StderrLines, line => line.Contains("\"iphone\"", StringComparison.Ordinal));
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, LinksPath));
    }

    [Fact]
    public async Task A_rules_file_without_rules_exits_with_invalid_data()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        string path = cli.WriteFile("rules.yaml", "rules: []\n");

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--rules-file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            "✗ The rules file holds no rules. Leave out --rules-file to get one web rule to the target URL.",
            cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, LinksPath));
    }

    [Fact]
    public async Task Apps_and_a_rules_file_cannot_be_combined()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--app", "com.example.shop", "--rules-file", "rules.yaml");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Use either --app or --rules-file, not both.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_missing_target_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "create", "--title", "Autumn sale");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Give the target URL, for example `kyberware links create https://example.com/page`."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_rules_file_does_not_replace_the_target()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "create", "--rules-file", "rules.yaml");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Give the target URL, for example `kyberware links create https://example.com/page`.",
                "  The CLI keeps a target URL on every link it creates, so that a later --target-url change also moves the default rule.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_utm_key_set_twice_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--utm", "utm_source=a", "--utm-source", "b");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ utm_source is set twice: by --utm and by --utm-source.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("--utm-source", "utm_source")]
    [InlineData("--utm-medium", "utm_medium")]
    [InlineData("--utm-campaign", "utm_campaign")]
    public async Task An_empty_utm_shortcut_says_to_leave_it_out_as_create_has_no_remove_utm(string option, string key)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, option, "");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + option + " needs a value. Leave the option out to set no " + key + "."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "slug-taken", "✗ That slug is already in use on this domain.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "unsafe-target", "✗ The server's URL safety policy refused the target URL.")]
    public async Task A_refused_link_exits_with_invalid_data(HttpStatusCode status, string type, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.AnswerWith(HttpMethod.Post, LinksPath, _ => CliHarness.ProblemResponse(status, type));

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--slug", "autumn");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.StartsWith(message, cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, LinksPath));
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_taken_slug_is_reported_once_with_the_server_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            LinksPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "slug-taken", "That slug is already in use on this domain."));

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--slug", "autumn");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["✗ That slug is already in use on this domain.", "  Choose a different slug or another domain."], cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_target_names_the_field_and_the_reason_once()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            LinksPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.UnprocessableEntity,
                "unsafe-target",
                "The target was refused by the syntax check: The target URL is not an absolute URL.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["target_url"] = ["The target URL is not an absolute URL."] }));

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The server's URL safety policy refused the target URL.", cli.StderrLines[0]);
        Assert.Equal("  target_url: The target URL is not an absolute URL.", cli.StderrLines[1]);
        Assert.StartsWith("  Check the URL: ", cli.StderrLines[2], StringComparison.Ordinal);
        Assert.DoesNotContain(cli.StderrLines, line => line.Contains("syntax check", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Json_prints_the_created_link_and_no_status_lines()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.LinkId, JsonNode.Parse(cli.Stdout)!["id"]!.GetValue<string>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_list_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerDomains(cli);
        AnswerCreated(cli);

        int exit = await cli.RunAsync("links", "create", LinkFixtures.TargetUrl, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.StdoutLines.Length);
        Assert.Equal("id,domain,slug,short_url,title,target_url,status,routing,tags,created_at,updated_at", cli.StdoutLines[0]);
        Assert.StartsWith(LinkFixtures.LinkId + ",go.example.com,autumn,", cli.StdoutLines[1], StringComparison.Ordinal);
    }

    /// <summary>Answers the domain list with the fixture domain, the default.</summary>
    private static void AnswerDomains(CliHarness cli) =>
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

    /// <summary>Answers the create request with the fixture link, as a replay would too: 201 without a Location header.</summary>
    private static void AnswerCreated(CliHarness cli) =>
        cli.Answer(HttpMethod.Post, LinksPath, HttpStatusCode.Created, LinkFixtures.Link());
}
