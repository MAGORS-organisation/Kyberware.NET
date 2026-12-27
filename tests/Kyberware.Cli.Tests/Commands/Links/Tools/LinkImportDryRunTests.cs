using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary>
/// The checks of <c>links import --dry-run</c> that the server makes without a database or the network:
/// the URL syntax check of every target, the deep link path and a link that has no target at all.
/// </summary>
public sealed class LinkImportDryRunTests
{
    private const string NotAbsolute = "The target URL is not an absolute URL.";

    private const string Whitespace = "The target URL contains a control character or whitespace.";

    private const string Credentials = "The target URL embeds credentials (user:pass@host), which are used to disguise the real host.";

    private const string SpecialHost = "The host of the target URL is a special use or internal name that never resolves to a public target.";

    private const string NotAPath =
        "The deep link path must be a path such as \"/product/123\", not an absolute or protocol-relative URL.";

    private const string Campaign = "\"campaign_id\":\"" + LinkFixtures.TemplateId + "\"";

    [Fact]
    public async Task A_target_the_server_refuses_by_its_syntax_makes_the_row_invalid()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("rows.csv", "target_url,ref\nhttps://a.example/1,row-2\nhttps://a.example/2,row-3\nnot-a-url,row-4\n");

        int exit = await cli.RunAsync("links", "import", file, "--dry-run");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains("! 1 of 3 rows is not valid.", cli.StderrLines);
        string row = Assert.Single(cli.StdoutLines, line => line.Contains("row-4", StringComparison.Ordinal));
        Assert.EndsWith("The target was refused by the syntax check: " + NotAbsolute, row.TrimEnd(), StringComparison.Ordinal);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
    }

    [Theory]
    [InlineData("ftp://a.example/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:pw@a.example/")]
    [InlineData("https://a.example/a b")]
    [InlineData("http://10.0.0.1/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://localhost:3000/x")]
    [InlineData("https://intranet/x")]
    [InlineData("long")]
    public async Task Every_target_the_server_refuses_offline_is_reported_in_the_server_words(string target)
    {
        if (target == "long")
        {
            target = "https://a.example/" + new string('a', TargetUrlPolicy.MaxUrlLength);
        }

        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, new JsonObject { ["target_url"] = target }.ToJsonString());

        UrlSafetyVerdict verdict = TargetUrlPolicy.ValidateSyntax(target);
        Assert.NotEqual(UrlSafetyLevel.Safe, verdict.Level);
        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"The target was refused by the {verdict.Source} check: {verdict.Reason}"),
            Detail(Assert.Single(results)));
    }

    [Fact]
    public async Task A_target_with_white_space_around_it_is_checked_trimmed_as_the_server_does()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, """{"target_url":"  https://a.example/1\t"}""");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["valid"], Statuses(results));
    }

    [Fact]
    public async Task A_row_without_a_target_is_checked_with_the_target_of_its_template()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerTemplate(cli, template => template["target_url"] = "not-a-url");

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            "{" + Campaign + "}",
            "{" + Campaign + ",\"target_url\":\"https://a.example/own\"}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["invalid", "valid"], Statuses(results));
        Assert.Equal("The template's target was refused by the syntax check: " + NotAbsolute, Detail(results[0]));
        Assert.Single(cli.RequestsTo(HttpMethod.Get, ToolTestSupport.TemplatePath));
    }

    [Theory]
    [InlineData("not-a-url", "The Open Graph image URL was refused by the syntax check: " + NotAbsolute)]
    [InlineData(" https://a.example/i.png", "The Open Graph image URL was refused by the syntax check: " + Whitespace)]
    [InlineData("http://localhost/i.png", "The Open Graph image URL was refused by the private_ip check: " + SpecialHost)]
    public async Task An_open_graph_image_the_server_refuses_makes_the_row_invalid(string image, string detail)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        JsonObject row = new() { ["target_url"] = "https://a.example/1", ["og"] = new JsonObject { ["image_url"] = image } };

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, row.ToJsonString());

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(detail, Detail(Assert.Single(results)));
    }

    [Theory]
    [InlineData("https://a.example/i.png")]
    [InlineData("   ")]
    public async Task An_open_graph_image_the_server_accepts_keeps_the_row_valid(string image)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        JsonObject row = new() { ["target_url"] = "https://a.example/1", ["og"] = new JsonObject { ["image_url"] = image } };

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, row.ToJsonString());

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["valid"], Statuses(results));
    }

    [Fact]
    public async Task A_csv_image_cell_is_trimmed_by_the_reader_before_the_check()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("rows.csv", "target_url,og_image_url\nhttps://a.example/1,\" https://a.example/i.png \"\n");

        int exit = await cli.RunAsync("links", "import", file, "--dry-run", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["valid"], Statuses(Results(cli)));
    }

    [Fact]
    public async Task The_open_graph_image_of_the_template_counts_only_when_the_row_has_no_open_graph_of_its_own()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerTemplate(cli, template => template["og"] = new JsonObject { ["image_url"] = "http://localhost/i.png" });

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            "{" + Campaign + ",\"target_url\":\"https://a.example/1\"}",
            "{" + Campaign + ",\"target_url\":\"https://a.example/2\",\"og\":{\"title\":\"Own\"}}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["invalid", "valid"], Statuses(results));
        Assert.Equal("The template's Open Graph image URL was refused by the private_ip check: " + SpecialHost, Detail(results[0]));
    }

    [Fact]
    public async Task A_bad_open_graph_image_is_reported_before_a_bad_target_as_the_server_does()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (_, List<JsonObject> results) = await DryRunAsync(cli, """{"target_url":"not-a-url","og":{"image_url":"not-an-image"}}""");

        Assert.Equal("The Open Graph image URL was refused by the syntax check: " + NotAbsolute, Detail(Assert.Single(results)));
    }

    [Fact]
    public async Task An_expired_url_the_server_refuses_makes_the_row_invalid()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "rows.csv",
            "target_url,expired_url\nhttps://a.example/1,not-a-url\nhttps://a.example/2,\"  https://a.example/gone \"\n");

        int exit = await cli.RunAsync("links", "import", file, "--dry-run", "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        List<JsonObject> results = Results(cli);
        Assert.Equal(["invalid", "valid"], Statuses(results));
        Assert.Equal("The expired URL was refused by the syntax check: " + NotAbsolute, Detail(results[0]));
    }

    [Fact]
    public async Task An_expired_url_with_white_space_around_it_is_checked_trimmed()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            """{"target_url":"https://a.example/1","expired_url":"  https://a.example/gone "}""");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["valid"], Statuses(results));
    }

    [Theory]
    [InlineData(
        """[{"id":"default","then":{"action":"web","url":"https://user:pw@a.example/"}}]""",
        "The routing rules are not valid: Rule 1 \"default\" · then.url: " + Credentials)]
    [InlineData(
        """[{"id":"default","then":{"action":"web","url":"https://a.example/a b"}}]""",
        "The routing rules are not valid: Rule 1 \"default\" · then.url: " + Whitespace)]
    [InlineData(
        """[{"id":"ios","when":{"platform":["ios"]},"then":{"action":"app_or_store","store_url":"http://localhost/app"}},{"id":"default","then":{"action":"web","url":"https://a.example/d"}}]""",
        "The routing rules are not valid: Rule 1 \"ios\" · then.store_url: " + SpecialHost)]
    [InlineData(
        """[{"id":"stop","when":{"platform":["ios"]},"then":{"action":"block","url":"http://localhost/blocked"}},{"id":"default","then":{"action":"web","url":"https://a.example/d"}}]""",
        "The routing rules are not valid: Rule 1 \"stop\" · then.url: " + SpecialHost)]
    public async Task A_rule_url_the_server_refuses_makes_the_row_invalid(string rules, string detail)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, "{\"target_url\":\"https://a.example/1\",\"routing_rules\":" + rules + "}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(detail, Detail(Assert.Single(results)));
    }

    [Fact]
    public async Task A_rule_url_with_a_scheme_the_rules_refuse_is_reported_once()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (_, List<JsonObject> results) = await DryRunAsync(
            cli,
            """{"target_url":"https://a.example/1","routing_rules":[{"id":"default","then":{"action":"web","url":"ftp://a.example/x"}}]}""");

        Assert.Equal(
            "The routing rules are not valid: Rule 1 \"default\" · then.url: Scheme \"ftp\" is not allowed; the url must be an absolute http or https URL.",
            Detail(Assert.Single(results)));
    }

    [Fact]
    public async Task A_rule_url_with_white_space_around_it_is_checked_trimmed()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            """{"target_url":"https://a.example/1","routing_rules":[{"id":"default","then":{"action":"web","url":"  https://a.example/r "}}]}""");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["valid"], Statuses(results));
    }

    [Fact]
    public async Task The_rules_of_the_template_are_checked_when_the_row_has_none()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerTemplate(
            cli,
            template => template["routing_rules"] = JsonNode.Parse(
                """[{"id":"default","then":{"action":"web","url":"https://user:pw@a.example/"}}]"""));

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            "{" + Campaign + "}",
            "{" + Campaign + ",\"routing_rules\":[{\"id\":\"own\",\"then\":{\"action\":\"web\",\"url\":\"https://a.example/own\"}}]}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["invalid", "valid"], Statuses(results));
        Assert.Equal("The template's routing rules are not valid: Rule 1 \"default\" · then.url: " + Credentials, Detail(results[0]));
    }

    [Theory]
    [InlineData("""{"routing_rules":[{"id":"d","then":{"action":"block"}}]}""")]
    [InlineData("""{"deeplink_path":"/product/1","routing_rules":[{"id":"d","then":{"action":"app_only"}}]}""")]
    public async Task A_link_whose_rules_name_no_url_and_that_has_no_target_needs_one(string row)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, row);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("A link needs a target.", Detail(Assert.Single(results)));
    }

    [Theory]
    [InlineData("""{"expired_url":"https://a.example/gone","routing_rules":[{"id":"d","then":{"action":"block"}}]}""")]
    [InlineData("""{"routing_rules":[{"id":"web","when":{"platform":["ios"]},"then":{"action":"web","url":"https://a.example/i"}},{"id":"d","then":{"action":"block"}}]}""")]
    public async Task A_link_with_one_url_anywhere_has_a_target(string row)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, row);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["valid"], Statuses(results));
    }

    [Fact]
    public async Task A_row_without_a_target_needs_one_from_its_template()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerTemplate(cli, _ => { });

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, "{" + Campaign + "}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            "The row has no target_url, and its template has neither a target URL nor routing rules.",
            Detail(Assert.Single(results)));
    }

    [Fact]
    public async Task A_template_whose_rules_name_no_url_gives_a_row_without_a_target_none()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerTemplate(cli, template => template["routing_rules"] = JsonNode.Parse("""[{"id":"d","then":{"action":"block"}}]"""));

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            "{" + Campaign + "}",
            "{" + Campaign + ",\"target_url\":\"https://a.example/own\"}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["invalid", "valid"], Statuses(results));
        Assert.Equal("A link needs a target.", Detail(results[0]));
    }

    [Theory]
    [InlineData("https://evil.example/x", NotAPath)]
    [InlineData("myapp://p/1", NotAPath)]
    [InlineData("myapp:product", "The deep link path must not begin with a URL scheme.")]
    public async Task A_deep_link_path_the_server_refuses_makes_the_row_invalid(string path, string detail)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        JsonObject row = new() { ["target_url"] = "https://a.example/1", ["deeplink_path"] = path };

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, row.ToJsonString());

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(detail, Detail(Assert.Single(results)));
    }

    [Theory]
    [InlineData("/product/1")]
    [InlineData("  /product/1  ")]
    public async Task A_deep_link_path_the_server_accepts_keeps_the_row_valid(string path)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        JsonObject row = new() { ["target_url"] = "https://a.example/1", ["deeplink_path"] = path };

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, row.ToJsonString());

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["valid"], Statuses(results));
    }

    [Fact]
    public async Task The_deep_link_path_of_the_template_counts_when_the_row_has_none()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerTemplate(cli, template => template["deeplink_path"] = "https://evil.example/x");

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            "{" + Campaign + ",\"target_url\":\"https://a.example/1\"}",
            "{" + Campaign + ",\"target_url\":\"https://a.example/2\",\"deeplink_path\":\"   \"}",
            "{" + Campaign + ",\"target_url\":\"https://a.example/3\",\"deeplink_path\":\"/own\"}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["invalid", "invalid", "valid"], Statuses(results));
        Assert.Equal("The template's deep link path must be a path such as \"/product/123\", not an absolute or protocol-relative URL.", Detail(results[0]));
        Assert.Equal(Detail(results[0]), Detail(results[1]));
        Assert.Single(cli.RequestsTo(HttpMethod.Get, ToolTestSupport.TemplatePath));
    }

    [Fact]
    public void The_urls_are_checked_in_the_server_order_trimmed_and_each_once()
    {
        List<RoutingRule> rules = JsonSerializer.Deserialize<List<RoutingRule>>(
            """
            [
              {"id":"stop","when":{"platform":["ios"]},"then":{"action":"block","url":"  https://a.example/x ","store_url":"https://store.example/app"}},
              {"id":"same","when":{"platform":["android"]},"then":{"action":"web","url":"HTTPS://A.EXAMPLE/GONE"}},
              {"id":"default","then":{"action":"web","url":"https://a.example/1","store_url":"  "}}
            ]
            """,
            KyberwareJson.Default)!;

        List<(string Url, string Field)> candidates = LinkImportCommand.TargetCandidates("https://a.example/1", " https://a.example/gone", rules);

        Assert.Equal(
            [
                ("https://a.example/1", "target_url"),
                ("https://a.example/gone", "expired_url"),
                ("https://a.example/x", "rules[0].then.url"),
                ("https://store.example/app", "rules[0].then.store_url"),
            ],
            candidates);
    }

    [Theory]
    [InlineData("\"og\":{\"title\":\"A\",\"image\":\"https://a.example/i.png\"}", "the field \"og.image\" is unknown or appears twice.")]
    [InlineData("\"og\":{\"title\":\"A\",\"title\":\"B\"}", "the field \"og.title\" is unknown or appears twice.")]
    [InlineData(
        "\"routing_rules\":[{\"id\":\"default\",\"then\":{\"action\":\"web\",\"url\":\"https://a.example/\",\"link\":\"x\"}}]",
        "the field \"routing_rules[0].then.link\" is unknown or appears twice.")]
    [InlineData(
        "\"routing_rules\":[{\"id\":\"rain\",\"when\":{\"weather\":[\"rain\"]},\"then\":{\"action\":\"block\"}}]",
        "the field \"routing_rules[0].when.weather\" is unknown or appears twice.")]
    [InlineData(
        "\"routing_rules\":[{\"id\":\"default\",\"then\":{\"action\":0,\"url\":\"https://a.example/\"}}]",
        "the value of \"routing_rules[0].then.action\" must be one of: web, app_or_store, store_only, app_only, block.")]
    [InlineData(
        "\"routing_rules\":[{\"id\":\"default\",\"then\":{\"action\":\"web\",\"url\":\"https://a.example/\",\"interstitial\":\"Auto\"}}]",
        "the value of \"routing_rules[0].then.interstitial\" must be one of: auto, always, never.")]
    [InlineData("\"routing_rules\":[{\"id\":\"default\"}]", "the value of \"routing_rules[0]\" is not complete or does not have the correct type.")]
    [InlineData("\"tags\":\"q4\"", "the value of \"tags\" is not complete or does not have the correct type.")]
    [InlineData(
        "\"starts_at\":\"2026-12-24T18:00:00\"",
        "the value of \"starts_at\" must be a time with Z or an offset, for example 2026-12-24T18:00:00Z or 2026-12-24T19:00:00+01:00.")]
    [InlineData(
        "\"expires_at\":\"2026-12-24\"",
        "the value of \"expires_at\" must be a time with Z or an offset, for example 2026-12-24T18:00:00Z or 2026-12-24T19:00:00+01:00.")]
    [InlineData(
        "\"expires_at\":1798135200",
        "the value of \"expires_at\" must be a time with Z or an offset, for example 2026-12-24T18:00:00Z or 2026-12-24T19:00:00+01:00.")]
    public async Task A_row_that_the_server_cannot_read_is_invalid_and_names_the_field(string member, string detail)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, "{\"target_url\":\"https://a.example/1\"," + member + "}");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("The row is not a valid link: " + detail, Detail(Assert.Single(results)));
    }

    [Theory]
    [InlineData("2026-12-24T18:00:00Z")]
    [InlineData("2026-12-24T18:00:00+01:00")]
    [InlineData("2026-12-24T18:00:00.5-05:00")]
    [InlineData("2026-12-24T18:00:00.0000000Z")]
    [InlineData("2026-12-24T18:00:00.123456789Z")]
    [InlineData("2026-12-24T18:00+01:00")]
    public async Task A_time_with_z_or_an_offset_keeps_the_row_valid(string time)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(cli, "{\"target_url\":\"https://a.example/1\",\"starts_at\":\"" + time + "\"}");

        Assert.True(exit == ExitCodes.Success, Detail(results[0]));
        Assert.Equal(["valid"], Statuses(results));
    }

    [Fact]
    public async Task A_utm_parameter_without_a_value_makes_the_row_invalid()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);

        (int exit, List<JsonObject> results) = await DryRunAsync(
            cli,
            """{"target_url":"https://a.example/1","utm":{"utm_medium":"email","utm_source":null}}""",
            """{"target_url":"https://a.example/2","utm":null}""");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["invalid", "valid"], Statuses(results));
        Assert.Equal("The UTM parameter \"utm_source\" has no value. Leave it out.", Detail(results[0]));
    }

    private static async Task SetUpAsync(CliHarness cli)
    {
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        ToolTestSupport.AnswerBulkCreated(cli);
    }

    /// <summary>Answers the template by its id with the fixture template, changed.</summary>
    private static void AnswerTemplate(CliHarness cli, Action<JsonObject> change)
    {
        JsonObject template = LinkFixtures.TemplateObject();
        change(template);
        cli.Answer(HttpMethod.Get, ToolTestSupport.TemplatePath, HttpStatusCode.OK, template.ToJsonString());
    }

    /// <summary>Runs a dry run of NDJSON rows with JSON output.</summary>
    private static async Task<(int Exit, List<JsonObject> Results)> DryRunAsync(CliHarness cli, params string[] rows)
    {
        string file = cli.WriteFile("links.ndjson", string.Join("\n", rows) + "\n");
        int exit = await cli.RunAsync("links", "import", file, "--dry-run", "--json");
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        return (exit, Results(cli));
    }

    private static List<JsonObject> Results(CliHarness cli) =>
        Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout)).Select(item => Assert.IsType<JsonObject>(item)).ToList();

    private static string[] Statuses(List<JsonObject> results) => results.Select(result => (string)result["status"]!).ToArray();

    private static string? Detail(JsonObject result) => (string?)result["detail"];
}
