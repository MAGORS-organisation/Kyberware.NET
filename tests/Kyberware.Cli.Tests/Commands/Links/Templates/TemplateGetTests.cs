using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Rules;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands.Links.Templates;

public sealed class TemplateGetTests
{
    [Fact]
    public async Task By_name_shows_every_value_and_the_routing_rules()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject full = TemplateTestData.Full();
        full["og"] = new JsonObject
        {
            ["title"] = "Autumn",
            ["description"] = "Big sale",
            ["image_url"] = "https://cdn.example.com/autumn.png",
            ["site_name"] = "Shop",
            ["type"] = "website",
            ["twitter_card"] = "summary",
        };
        cli.Answer(
            HttpMethod.Get,
            TemplateTestData.TemplatesPath,
            HttpStatusCode.OK,
            LinkFixtures.Templates(LinkFixtures.TemplateObject("Winter", TemplateTestData.OtherTemplateId), full));

        int exit = await cli.RunAsync("links", "templates", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Autumn", cli.DetailValue("Name"));
        Assert.Equal(LinkFixtures.TemplateId, cli.DetailValue("ID"));
        Assert.Equal(LinkFixtures.TargetUrl, cli.DetailValue("Target URL"));
        Assert.Equal("/campaign/autumn", cli.DetailValue("Deep link path"));
        Assert.Equal("q4, sale", cli.DetailValue("Tags"));
        Assert.Equal("utm_campaign=autumn, utm_source=newsletter", cli.DetailValue("UTM"));
        Assert.Equal(
            "title: Autumn · description: Big sale · image: https://cdn.example.com/autumn.png · site name: Shop · type: website · twitter card: summary",
            cli.DetailValue("Open Graph"));
        Assert.Equal("2026-11-10 10:00", cli.DetailValue("Created"));

        LinkTemplateResponse template = Read(full);
        string[] routing = ["", "Routing", .. RuleDescriber.Describe(template.RoutingRules).Select(line => "  " + line)];
        Assert.Equal(routing, cli.StdoutLines[^routing.Length..]);
        Assert.Equal("  1. platform ios → app or store " + TemplateTestData.IosStore, cli.StdoutLines[^2]);

        AssertOneGet(cli, TemplateTestData.TemplatesPath);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task By_id_reads_that_template_only()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, TemplateTestData.Full().ToJsonString());

        int exit = await cli.RunAsync("links", "templates", "get", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Autumn", cli.DetailValue("Name"));
        AssertOneGet(cli, TemplateTestData.TemplatePath);
    }

    [Fact]
    public async Task Without_rules_and_values_the_rows_show_dashes_and_the_routing_section_says_so()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject bare = LinkFixtures.TemplateObject();
        bare["utm"] = new JsonObject();
        bare["tags"] = new JsonArray();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, bare.ToJsonString());

        int exit = await cli.RunAsync("links", "templates", "get", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("-", cli.DetailValue("Target URL"));
        Assert.Equal("-", cli.DetailValue("Deep link path"));
        Assert.Equal("-", cli.DetailValue("Tags"));
        Assert.Equal("-", cli.DetailValue("UTM"));
        Assert.Equal("-", cli.DetailValue("Open Graph"));
        string[] routing = ["", "Routing", "  No rules: links created from it get their own or the default rule."];
        Assert.Equal(routing, cli.StdoutLines[^3..]);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task A_name_several_templates_share_is_ambiguous()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            TemplateTestData.TemplatesPath,
            HttpStatusCode.OK,
            LinkFixtures.Templates(LinkFixtures.TemplateObject(), LinkFixtures.TemplateObject("autumn", TemplateTestData.OtherTemplateId)));

        int exit = await cli.RunAsync("links", "templates", "get", "Autumn");

        Assert.Equal(ExitCodes.Usage, exit);
        string[] expected =
        [
            "✗ Several templates are named \"Autumn\": " + LinkFixtures.TemplateId + ", " + TemplateTestData.OtherTemplateId + ".",
            "  Use the id.",
        ];
        Assert.Equal(expected, cli.StderrLines);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task An_unknown_name_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("links", "templates", "get", "Spring");

        Assert.Equal(ExitCodes.NotFound, exit);
        string[] expected = ["✗ There is no template named \"Spring\".", "  `kyberware links templates list` shows the templates."];
        Assert.Equal(expected, cli.StderrLines);
    }

    [Fact]
    public async Task An_unknown_id_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "get", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal("✗ There is no template with the id " + LinkFixtures.TemplateId + ".", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_name_older_than_the_200_newest_templates_needs_its_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject[] templates = Enumerable.Range(1, 200)
            .Select(index => LinkFixtures.TemplateObject(
                "Template " + index.ToString(CultureInfo.InvariantCulture),
                "0193a7c2-0000-7000-8000-" + index.ToString("D12", CultureInfo.InvariantCulture)))
            .ToArray();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(templates));

        int exit = await cli.RunAsync("links", "templates", "get", "Autumn");

        Assert.Equal(ExitCodes.NotFound, exit);
        string[] expected =
        [
            "✗ There is no template named \"Autumn\".",
            "  The server lists only the 200 newest templates, so an older one needs its id; `kyberware links templates list` shows the templates.",
        ];
        Assert.Equal(expected, cli.StderrLines);
    }

    [Fact]
    public async Task Rules_another_client_stored_with_null_entries_are_shown_instead_of_failing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject template = LinkFixtures.TemplateObject();
        JsonObject abRule = new()
        {
            ["id"] = "ab",
            ["when"] = new JsonObject { ["ab"] = new JsonArray((JsonNode?)null, new JsonObject { ["variant"] = "b", ["percent"] = 50 }) },
            ["then"] = new JsonObject { ["action"] = "web", ["url"] = LinkFixtures.TargetUrl },
        };
        JsonObject noAction = new() { ["id"] = "ios", ["when"] = new JsonObject { ["platform"] = new JsonArray("ios") }, ["then"] = null };
        template["routing_rules"] = new JsonArray((JsonNode?)null, abRule, noAction);
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, template.ToJsonString());

        int exit = await cli.RunAsync("links", "templates", "get", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "",
                "Routing",
                "  1. empty rule",
                "  2. A/B b 50% → web " + LinkFixtures.TargetUrl,
                "  3. platform ios → no action",
            ],
            cli.StdoutLines[^5..]);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--output yaml")]
    public async Task A_machine_format_writes_a_template_with_a_null_rule_and_succeeds(string format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject template = LinkFixtures.TemplateObject();
        template["routing_rules"] = new JsonArray((JsonNode?)null);
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, template.ToJsonString());

        int exit = await cli.RunAsync(["links", "templates", "get", LinkFixtures.TemplateId, .. format.Split(' ')]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(LinkFixtures.TemplateId, cli.Stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Json_is_the_template_in_the_wire_format()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, TemplateTestData.Full().ToJsonString());

        int exit = await cli.RunAsync("links", "templates", "get", LinkFixtures.TemplateId, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? document = JsonNode.Parse(cli.Stdout);
        Assert.True(
            JsonNode.DeepEquals(TemplateTestData.Full(), document),
            "The JSON differs from the template the server sent: " + document?.ToJsonString());
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Yaml_is_the_template_without_the_table_sections()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, LinkFixtures.TemplateObject().ToJsonString());

        int exit = await cli.RunAsync("links", "templates", "get", LinkFixtures.TemplateId, "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("name: Autumn", cli.StdoutLines);
        Assert.DoesNotContain(cli.StdoutLines, line => line.Contains("No rules", StringComparison.Ordinal));
        Assert.DoesNotContain("Routing", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_list_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, TemplateTestData.Full().ToJsonString());

        int exit = await cli.RunAsync("links", "templates", "get", LinkFixtures.TemplateId, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,name,target_url,rules,tags,created_at",
            LinkFixtures.TemplateId + ",Autumn," + LinkFixtures.TargetUrl + ",2,q4;sale,2026-11-10T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
    }

    private static void AssertOneGet(CliHarness cli, string path)
    {
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(path, request.Uri.AbsolutePath);
    }

    private static LinkTemplateResponse Read(JsonObject template) =>
        JsonSerializer.Deserialize<LinkTemplateResponse>(template.ToJsonString(), KyberwareJson.Default)!;
}
