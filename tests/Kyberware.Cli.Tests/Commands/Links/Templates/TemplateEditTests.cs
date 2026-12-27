using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Templates;

public sealed class TemplateEditTests
{
    [Fact]
    public async Task Only_the_given_member_is_sent()
    {
        // The server keeps each other member, also one that somebody else changed after the command read the template.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCurrent(cli, TemplateTestData.Full());
        JsonObject updated = TemplateTestData.Full();
        updated["name"] = "Autumn 2026";
        AnswerPatched(cli, updated);

        int exit = await cli.RunAsync("links", "templates", "edit", LinkFixtures.TemplateId, "--name", " Autumn 2026 ");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Collection(
            cli.Requests,
            request => Assert.Equal((HttpMethod.Get, TemplateTestData.TemplatePath), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Equal((HttpMethod.Patch, TemplateTestData.TemplatePath), (request.Method, request.Uri.AbsolutePath)));
        CapturedRequest patch = SinglePatch(cli);
        Assert.Equal("""{"name":"Autumn 2026"}""", patch.Body);
        TemplateTestData.AssertIdempotencyKey(patch);
        Assert.Equal(["✓ Template \"Autumn 2026\" updated.", "· Links created from it earlier keep their values."], cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_name_finds_the_template_in_the_list()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            TemplateTestData.TemplatesPath,
            HttpStatusCode.OK,
            LinkFixtures.Templates(TemplateTestData.Full(), LinkFixtures.TemplateObject("Winter", TemplateTestData.OtherTemplateId)));
        AnswerPatched(cli, TemplateTestData.Full());

        int exit = await cli.RunAsync("links", "templates", "edit", "autumn", "--target-url", "https://shop.example.com/fall");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("""{"target_url":"https://shop.example.com/fall"}""", SinglePatch(cli).Body);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task Empty_values_remove_the_target_url_and_the_deep_link_path() =>
        await AssertPatchAsync("""{"target_url":"","deeplink_path":""}""", "--target-url", "", "--deeplink-path", "");

    [Fact]
    public async Task Clear_options_remove_the_utm_parameters_the_open_graph_metadata_the_rules_and_the_tags() =>
        await AssertPatchAsync(
            """{"utm":{},"routing_rules":[],"og":null,"tags":[]}""", "--clear-utm", "--clear-og", "--clear-rules", "--tags", "");

    [Fact]
    public async Task Clear_utm_then_utm_keeps_only_the_new_parameter() =>
        await AssertPatchAsync("""{"utm":{"utm_source":"x"}}""", "--utm", "utm_source=x", "--clear-utm");

    [Fact]
    public async Task Remove_utm_then_utm_keeps_the_new_value_of_the_key() =>
        await AssertPatchAsync(
            """{"utm":{"utm_source":"newsletter","utm_campaign":"winter"}}""", "--utm-campaign", "winter", "--remove-utm", "utm_campaign");

    [Fact]
    public async Task Remove_utm_drops_a_key_and_keeps_the_others() =>
        await AssertPatchAsync("""{"utm":{"utm_source":"newsletter"}}""", "--remove-utm", "utm_campaign");

    [Fact]
    public async Task Clear_og_then_og_title_keeps_only_the_new_title() =>
        await AssertPatchAsync("""{"og":{"title":"Fall"}}""", "--og-title", "Fall", "--clear-og");

    [Fact]
    public async Task An_og_option_sets_its_field_and_keeps_the_others() =>
        await AssertPatchAsync("""{"og":{"title":"Autumn","description":"Big sale","type":"website"}}""", "--og-description", "Big sale");

    [Fact]
    public async Task Removing_the_last_og_field_removes_the_metadata() =>
        await AssertPatchAsync("""{"og":null}""", "--og-title", "", "--og-type", "");

    [Fact]
    public async Task Tag_options_remove_then_add() =>
        await AssertPatchAsync("""{"tags":["q4","sale","black-friday"]}""", "--add-tag", "Black-Friday", "--remove-tag", "sale", "--tag", "sale");

    [Fact]
    public async Task Tags_replace_every_tag() =>
        await AssertPatchAsync("""{"tags":["winter","q1"]}""", "--tags", "Winter, q1");

    [Fact]
    public async Task A_rules_file_replaces_the_rules()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCurrent(cli, TemplateTestData.Full());
        AnswerPatched(cli, TemplateTestData.Full());
        string path = cli.WriteFile("rules.yaml", "- id: default\n  then: {action: web, url: \"https://shop.example.com/fall\"}\n");

        int exit = await cli.RunAsync("links", "templates", "edit", LinkFixtures.TemplateId, "--rules-file", path);

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject rule = TemplateTestData.DefaultRule();
        rule["then"]!["url"] = "https://shop.example.com/fall";
        TemplateTestData.AssertJson(new JsonObject { ["routing_rules"] = new JsonArray(rule) }, SinglePatch(cli).Body);
    }

    [Fact]
    public async Task An_empty_rules_file_removes_the_rules()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCurrent(cli, TemplateTestData.Full());
        AnswerPatched(cli, TemplateTestData.Full());
        string path = cli.WriteFile("rules.yaml", "rules: []\n");

        int exit = await cli.RunAsync("links", "templates", "edit", LinkFixtures.TemplateId, "--rules-file", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("""{"routing_rules":[]}""", SinglePatch(cli).Body);
    }

    [Fact]
    public async Task Invalid_rules_stop_the_command_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string path = cli.WriteFile("rules.yaml", "- id: ios\n  when: {platform: [iOS-17]}\n  then: {action: web, url: \"https://example.com\"}\n");

        int exit = await cli.RunAsync("links", "templates", "edit", LinkFixtures.TemplateId, "--rules-file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The rules in " + path + " are not valid:", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Nothing_to_change_is_a_usage_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "edit", "Autumn");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Nothing to change. Name at least one option, for example --name."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("--add-tag")]
    [InlineData("--remove-tag")]
    [InlineData("--tag")]
    public async Task Tags_excludes_the_other_tag_options(string option)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "edit", "Autumn", "--tags", "q4", option, "sale");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Use either --tags or " + option + ", not both."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_rules_file_excludes_clear_rules()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string path = cli.WriteFile("rules.yaml", "rules: []\n");

        int exit = await cli.RunAsync("links", "templates", "edit", "Autumn", "--rules-file", path, "--clear-rules");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Use either --rules-file or --clear-rules, not both."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_blank_new_name_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "edit", "Autumn", "--name", " ");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ The template name must be 1 to 200 characters."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_empty_utm_shortcut_points_to_remove_utm()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "edit", "Autumn", "--utm-campaign", " ");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --utm-campaign needs a value. Remove a UTM parameter with --remove-utm utm_campaign."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_unknown_template_is_not_found_and_nothing_is_sent()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "templates", "edit", LinkFixtures.TemplateId, "--name", "Winter");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal("✗ There is no template with the id " + LinkFixtures.TemplateId + ".", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task Json_prints_the_updated_template()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCurrent(cli, TemplateTestData.Full());
        JsonObject updated = TemplateTestData.Full();
        updated["name"] = "Winter";
        AnswerPatched(cli, updated);

        int exit = await cli.RunAsync("links", "templates", "edit", LinkFixtures.TemplateId, "--name", "Winter", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? document = JsonNode.Parse(cli.Stdout);
        Assert.True(JsonNode.DeepEquals(updated, document), "The JSON is not the updated template: " + document?.ToJsonString());
        Assert.Equal(["✓ Template \"Winter\" updated.", "· Links created from it earlier keep their values."], cli.StderrLines);
    }

    [Fact]
    public async Task Csv_prints_one_row_with_the_list_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCurrent(cli, TemplateTestData.Full());
        AnswerPatched(cli, TemplateTestData.Full());

        int exit = await cli.RunAsync("links", "templates", "edit", LinkFixtures.TemplateId, "--tag", "x", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,name,target_url,rules,tags,created_at",
            LinkFixtures.TemplateId + ",Autumn," + LinkFixtures.TargetUrl + ",2,q4;sale,2026-11-10T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
    }

    private static async Task AssertPatchAsync(string expected, params string[] options)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCurrent(cli, TemplateTestData.Full());
        AnswerPatched(cli, TemplateTestData.Full());

        int exit = await cli.RunAsync(["links", "templates", "edit", LinkFixtures.TemplateId, .. options]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(expected, SinglePatch(cli).Body);
    }

    private static void AnswerCurrent(CliHarness cli, JsonObject template) =>
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, template.ToJsonString());

    private static void AnswerPatched(CliHarness cli, JsonObject template) =>
        cli.Answer(HttpMethod.Patch, TemplateTestData.TemplatePath, HttpStatusCode.OK, template.ToJsonString());

    private static CapturedRequest SinglePatch(CliHarness cli) =>
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, TemplateTestData.TemplatePath));
}
