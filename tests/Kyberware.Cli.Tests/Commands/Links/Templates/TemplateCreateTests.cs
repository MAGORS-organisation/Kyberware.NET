using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Rules;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Templates;

public sealed class TemplateCreateTests
{
    private const string RulesText = """
        rules:
          - id: ios
            when:
              platform: [ios]
            then:
              action: app_or_store
              store_url: https://apps.apple.com/app/id123456789
          - id: default
            then:
              action: web
              url: https://shop.example.com/autumn
        """;

    [Fact]
    public async Task Sends_every_value_and_says_how_to_use_the_template()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject("Autumn sale"));

        int exit = await cli.RunAsync(
            "links", "templates", "create",
            "--name", " Autumn sale ",
            "--target-url", LinkFixtures.TargetUrl,
            "--deeplink-path", "/campaign/autumn",
            "--tag", "Q4",
            "--tag", "sale, q4",
            "--utm", "utm_source=newsletter",
            "--utm-campaign", "autumn",
            "--og-title", "Autumn",
            "--og-description", "Big sale",
            "--og-image", "https://cdn.example.com/autumn.png",
            "--og-site-name", "Shop",
            "--og-type", "website",
            "--og-twitter-card", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest request = SinglePost(cli);
        JsonObject expected = new()
        {
            ["name"] = "Autumn sale",
            ["utm"] = new JsonObject { ["utm_source"] = "newsletter", ["utm_campaign"] = "autumn" },
            ["routing_rules"] = new JsonArray(),
            ["target_url"] = LinkFixtures.TargetUrl,
            ["deeplink_path"] = "/campaign/autumn",
            ["og"] = new JsonObject
            {
                ["title"] = "Autumn",
                ["description"] = "Big sale",
                ["image_url"] = "https://cdn.example.com/autumn.png",
                ["site_name"] = "Shop",
                ["type"] = "website",
                ["twitter_card"] = "summary",
            },
            ["tags"] = new JsonArray("q4", "sale"),
        };
        TemplateTestData.AssertJson(expected, request.Body);
        Assert.StartsWith("application/json", request.ContentType, StringComparison.Ordinal);
        TemplateTestData.AssertIdempotencyKey(request);

        string[] lines =
        [
            "✓ Template \"Autumn sale\" created: " + LinkFixtures.TemplateId + ".",
            "· Use it with `kyberware links create <url> --template \"Autumn sale\"`",
        ];
        Assert.Equal(lines, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_template_with_a_name_only_sends_empty_collections()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject expected = new()
        {
            ["name"] = "Autumn",
            ["utm"] = new JsonObject(),
            ["routing_rules"] = new JsonArray(),
            ["tags"] = new JsonArray(),
        };
        TemplateTestData.AssertJson(expected, SinglePost(cli).Body);
        Assert.Equal("· Use it with `kyberware links create <url> --template Autumn`", cli.StdoutLines[1]);
    }

    [Fact]
    public async Task Empty_open_graph_and_target_values_are_left_out()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());

        int exit = await cli.RunAsync(
            "links", "templates", "create", "--name", "Autumn", "--target-url", " ", "--og-title", "", "--og-type", " ");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = JsonNode.Parse(SinglePost(cli).Body!)!.AsObject();
        Assert.False(body.ContainsKey("og"), "An Open Graph object without values was sent.");
        Assert.False(body.ContainsKey("target_url"), "A blank target URL was sent.");
    }

    [Fact]
    public async Task The_name_is_required()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "create", "--target-url", LinkFixtures.TargetUrl);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("--name", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_name_is_refused(string name)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "create", "--name", name);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ The template name must be 1 to 200 characters."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_name_longer_than_200_characters_is_refused_and_200_are_accepted()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject(new string('n', 200)));

        int refused = await cli.RunAsync("links", "templates", "create", "--name", new string('n', 201));
        int accepted = await cli.RunAsync("links", "templates", "create", "--name", " " + new string('n', 200) + " ");

        Assert.Equal(ExitCodes.Usage, refused);
        Assert.Equal(ExitCodes.Success, accepted);
        Assert.Equal(new string('n', 200), JsonNode.Parse(SinglePost(cli).Body!)!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_rules_file_sends_its_rules()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());
        string path = cli.WriteFile("rules.yaml", RulesText);

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", path);

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? rules = JsonNode.Parse(SinglePost(cli).Body!)!["routing_rules"];
        Assert.True(
            JsonNode.DeepEquals(new JsonArray(TemplateTestData.IosRule(), TemplateTestData.DefaultRule()), rules),
            "The rules sent differ from the file: " + rules?.ToJsonString());
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Rules_can_come_from_standard_input()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());
        cli.StdinBytes = Encoding.UTF8.GetBytes(RulesText);

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", "-");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? rules = JsonNode.Parse(SinglePost(cli).Body!)!["routing_rules"];
        Assert.Equal(2, rules!.AsArray().Count);
    }

    [Theory]
    [InlineData("rules: []\n")]
    [InlineData("# Nothing here yet.\n")]
    [InlineData("")]
    public async Task An_empty_rules_file_means_no_rules(string text)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());
        string path = cli.WriteFile("rules.yaml", text);

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", path);

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? rules = JsonNode.Parse(SinglePost(cli).Body!)!["routing_rules"];
        Assert.Empty(rules!.AsArray());
    }

    [Fact]
    public async Task Problems_in_the_rules_file_stop_the_command_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        const string yaml = """
            rules:
              - id: cz
                when:
                  country: [CZE]
                then: {action: web, url: "https://example.com/cz"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;
        string path = cli.WriteFile("rules.yaml", yaml);

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string[] lines = cli.StderrLines;
        Assert.Equal("✗ The rules in " + path + " are not valid:", lines[0]);
        Assert.StartsWith("  Rule 1 \"cz\" · when.country[0] (line 4): \"CZE\" is not an ISO 3166-1 alpha-2 country code", lines[1], StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Problems_in_rules_from_standard_input_name_standard_input()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.StdinBytes = Encoding.UTF8.GetBytes("rules:\n  - id: ios\n    when: {platform: [ios]}\n    then: {action: web, url: \"https://example.com\"}\n");

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", "-");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The rules in standard input are not valid:", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Advice_on_the_rules_is_a_warning_and_the_template_is_created()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());
        const string yaml = """
            rules:
              - id: sk
                when: {language: [sk-SK]}
                then: {action: web, url: "https://example.com/sk"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;
        string path = cli.WriteFile("rules.yaml", yaml);

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", path);

        Assert.Equal(ExitCodes.Success, exit);
        RulesFileResult parsed = RulesFile.ParseOrThrow(yaml, path, allowEmpty: true);
        RuleProblem advice = Assert.Single(parsed.Advice);
        Assert.Equal(["! " + RuleProblemFormatter.Format(advice, parsed.Rules)], cli.StderrLines);
        Assert.StartsWith("! Rule 1 \"sk\" · when.language[0]", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, TemplateTestData.TemplatesPath));
    }

    [Fact]
    public async Task A_missing_rules_file_is_a_usage_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string path = Path.Combine(cli.ScratchPath, "missing.yaml");

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", path);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ The file " + path + " does not exist."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task An_empty_rules_file_name_is_a_usage_error_instead_of_a_crash(string path)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--rules-file", path);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ The file name is empty."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_malformed_utm_value_is_a_usage_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--utm", "newsletter");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --utm needs key=value, for example --utm utm_source=newsletter."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_empty_utm_shortcut_says_to_leave_it_out_as_create_has_no_remove_utm()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--utm-source", "");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --utm-source needs a value. Leave the option out to set no utm_source."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Json_prints_the_created_template_and_the_status_lines_on_standard_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, TemplateTestData.Full());

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? document = JsonNode.Parse(cli.Stdout);
        Assert.True(JsonNode.DeepEquals(TemplateTestData.Full(), document), "The JSON is not the created template: " + document?.ToJsonString());
        string[] status =
        [
            "✓ Template \"Autumn\" created: " + LinkFixtures.TemplateId + ".",
            "· Use it with `kyberware links create <url> --template Autumn`",
        ];
        Assert.Equal(status, cli.StderrLines);
    }

    [Fact]
    public async Task Csv_prints_one_row_with_the_list_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());

        int exit = await cli.RunAsync("links", "templates", "create", "--name", "Autumn", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,name,target_url,rules,tags,created_at",
            LinkFixtures.TemplateId + ",Autumn,,0,q4,2026-11-10T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
    }

    [Fact]
    public async Task Every_create_sends_a_new_idempotency_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, LinkFixtures.TemplateObject());

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("links", "templates", "create", "--name", "Autumn"));
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("links", "templates", "create", "--name", "Autumn"));

        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, TemplateTestData.TemplatesPath);
        Assert.Equal(2, posts.Count);
        Assert.NotEqual(TemplateTestData.AssertIdempotencyKey(posts[0]), TemplateTestData.AssertIdempotencyKey(posts[1]));
    }

    private static void AnswerCreated(CliHarness cli, JsonObject template) =>
        cli.Answer(HttpMethod.Post, TemplateTestData.TemplatesPath, HttpStatusCode.Created, template.ToJsonString());

    private static CapturedRequest SinglePost(CliHarness cli) =>
        Assert.Single(cli.RequestsTo(HttpMethod.Post, TemplateTestData.TemplatesPath));
}
