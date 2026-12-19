using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Templates;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Templates;

public sealed class TemplateListTests
{
    [Fact]
    public async Task The_table_shows_name_id_target_rule_count_tags_and_creation_time()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject bare = LinkFixtures.TemplateObject("Winter", TemplateTestData.OtherTemplateId);
        bare["tags"] = new JsonArray();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(TemplateTestData.Full(), bare));

        int exit = await cli.RunAsync("links", "templates", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(3, lines.Length);
        Assert.Equal(["Name", "ID", "Target URL", "Rules", "Tags", "Created"], TemplateTestData.Cells(lines[0]));
        Assert.Equal(
            ["Autumn", LinkFixtures.TemplateId, LinkFixtures.TargetUrl, "2", "q4, sale", "2026-11-10 10:00"],
            TemplateTestData.Cells(lines[1]));
        Assert.Equal(["Winter", TemplateTestData.OtherTemplateId, "-", "-", "-", "2026-11-10 10:00"], TemplateTestData.Cells(lines[2]));
        Assert.Equal(string.Empty, cli.Stderr);
        AssertOneListRequest(cli);
    }

    [Fact]
    public async Task The_creation_time_is_shown_in_the_local_time_zone()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.LocalTimeZone = TimeZoneInfo.CreateCustomTimeZone("Plus2", TimeSpan.FromHours(2), "Plus2", "Plus2");
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("links", "templates", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("2026-11-10 12:00", TemplateTestData.Cells(cli.StdoutLines[1])[^1]);
    }

    [Fact]
    public async Task Without_templates_the_table_says_there_are_none_yet()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates());

        int exit = await cli.RunAsync("links", "templates", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no templates yet."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_full_list_of_200_warns_that_older_templates_are_left_out()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(ManyTemplates(200)));

        int exit = await cli.RunAsync("links", "templates", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(201, cli.StdoutLines.Length);
        Assert.Equal(["! The server lists only the 200 newest templates."], cli.StderrLines);
    }

    [Fact]
    public async Task A_shorter_list_has_no_warning()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(ManyTemplates(199)));

        int exit = await cli.RunAsync("links", "templates", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task The_warning_goes_to_standard_error_in_json_too()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(ManyTemplates(200)));

        int exit = await cli.RunAsync("links", "templates", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.Equal(200, document.RootElement.GetArrayLength());
        Assert.Equal(["! " + TemplateListCommand.LimitWarning], cli.StderrLines);
    }

    [Fact]
    public async Task Json_is_the_array_of_templates_in_the_wire_format()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(TemplateTestData.Full()));

        int exit = await cli.RunAsync("links", "templates", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? document = JsonNode.Parse(cli.Stdout);
        JsonArray items = Assert.IsType<JsonArray>(document);
        JsonNode item = Assert.Single(items)!;
        Assert.True(
            JsonNode.DeepEquals(TemplateTestData.Full(), item),
            "The JSON item differs from the template the server sent: " + item.ToJsonString());
    }

    [Fact]
    public async Task Csv_has_the_list_columns_with_counts_tags_and_iso_times()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            TemplateTestData.TemplatesPath,
            HttpStatusCode.OK,
            LinkFixtures.Templates(TemplateTestData.Full(), LinkFixtures.TemplateObject("Winter", TemplateTestData.OtherTemplateId)));

        int exit = await cli.RunAsync("links", "templates", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,name,target_url,rules,tags,created_at",
            LinkFixtures.TemplateId + ",Autumn," + LinkFixtures.TargetUrl + ",2,q4;sale,2026-11-10T10:00:00.0000000+00:00",
            TemplateTestData.OtherTemplateId + ",Winter,,0,q4,2026-11-10T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Contains("\r\n", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_templates_command_lists_its_commands_in_help()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "templates", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(TemplateCommands.Description, cli.Stdout, StringComparison.Ordinal);
        string[] commands = ["list", "get", "create", "edit", "delete"];
        int[] positions = commands
            .Select(command => Array.FindIndex(cli.StdoutLines, line => line.TrimStart().StartsWith(command + " ", StringComparison.Ordinal)))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0, "A template command is missing from the help."));
        Assert.Equal(positions.Order().ToArray(), positions);
        Assert.Contains("List the templates, newest first.", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("Change a template. Only the options you give change.", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_links_help_lists_the_templates_command()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(cli.StdoutLines, line => line.TrimStart().StartsWith("templates ", StringComparison.Ordinal));
    }

    private static void AssertOneListRequest(CliHarness cli)
    {
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(TemplateTestData.TemplatesPath, request.Uri.AbsolutePath);
        Assert.Equal(string.Empty, request.Uri.Query);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    private static JsonObject[] ManyTemplates(int count) =>
        Enumerable.Range(1, count)
            .Select(index => LinkFixtures.TemplateObject(
                "Template " + index.ToString(CultureInfo.InvariantCulture),
                "0193a7c2-0000-7000-8000-" + index.ToString("D12", CultureInfo.InvariantCulture)))
            .ToArray();
}
