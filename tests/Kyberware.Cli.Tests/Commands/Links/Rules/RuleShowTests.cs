using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Rules;
using Kyberware.Cli.Rules;
using Kyberware.Cli.Tests.Rules;

namespace Kyberware.Cli.Tests.Commands.Links.Rules;

public sealed class RuleShowTests
{
    [Fact]
    public async Task The_table_names_the_link_and_lists_every_rule_with_its_condition_and_action()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "show", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal("· Routing rules of go.example.com/autumn, version 3. The first rule that matches wins.", lines[0]);
        string header = Assert.Single(lines, line => line.StartsWith("#  ID", StringComparison.Ordinal));
        Assert.Contains("When", header, StringComparison.Ordinal);
        Assert.Contains("Then", header, StringComparison.Ordinal);
        string ios = Assert.Single(lines, line => line.StartsWith("1  ios ", StringComparison.Ordinal));
        Assert.Contains("platform ios", ios, StringComparison.Ordinal);
        Assert.Contains("app or store " + RuleCommandSupport.IosStore, ios, StringComparison.Ordinal);
        string android = Assert.Single(lines, line => line.StartsWith("2  android-sk ", StringComparison.Ordinal));
        Assert.Contains("platform android · country SK", android, StringComparison.Ordinal);
        string fallback = Assert.Single(lines, line => line.StartsWith("3  default ", StringComparison.Ordinal));
        Assert.Contains("everyone else", fallback, StringComparison.Ordinal);
        Assert.Contains("web " + LinkFixtures.TargetUrl, fallback, StringComparison.Ordinal);
        Assert.Empty(cli.Stderr);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_lone_default_rule_matches_everyone()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli, RuleCommandSupport.Link(new JsonArray(LinkFixtures.DefaultRule())));

        int exit = await cli.RunAsync("links", "rules", "show", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        string row = Assert.Single(cli.StdoutLines, line => line.StartsWith("1  default ", StringComparison.Ordinal));
        Assert.Contains("everyone", row, StringComparison.Ordinal);
        Assert.DoesNotContain("everyone else", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_is_the_rules_document_without_the_automatic_interstitial()
    {
        using CliHarness cli = new();
        JsonArray rules = RuleCommandSupport.ThreeRules();
        rules[0]!["then"]!["interstitial"] = "always";
        rules[1]!["then"]!["interstitial"] = "auto";
        await RuleCommandSupport.SeedLinkAsync(cli, RuleCommandSupport.Link(rules));

        int exit = await cli.RunAsync("links", "rules", "show", "autumn", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray expected = RuleCommandSupport.ThreeRules();
        expected[0]!["then"]!["interstitial"] = "always";
        Assert.True(RuleCommandSupport.SameJson(new JsonObject { ["rules"] = expected }, JsonNode.Parse(cli.Stdout)));
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task Yaml_has_no_header_and_applies_with_edit_file_as_no_change()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync("links", "rules", "show", "autumn", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        string yaml = cli.Stdout;
        Assert.StartsWith("rules:\n  - id: ios\n", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("#", yaml, StringComparison.Ordinal);
        Assert.Equal(3, RulesYaml.Read(yaml).Rules!.Count);

        string path = cli.WriteFile("rules.yaml", yaml);
        cli.ClearOutput();
        exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(new[] { "· The rules did not change, so nothing was saved." }, cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Json_output_applies_with_edit_file_too()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "show", "autumn", "--json");
        string path = cli.WriteFile("rules.json", cli.Stdout);
        cli.ClearOutput();
        int applied = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ExitCodes.Success, applied);
        Assert.Equal(new[] { "· The rules did not change, so nothing was saved." }, cli.StdoutLines);
    }

    [Fact]
    public async Task Csv_has_one_row_per_rule_with_wire_names()
    {
        using CliHarness cli = new();
        JsonArray rules = RuleCommandSupport.ThreeRules();
        rules[0]!["then"]!["deeplink_path"] = "/campaign/autumn";
        await RuleCommandSupport.SeedLinkAsync(cli, RuleCommandSupport.Link(rules));

        int exit = await cli.RunAsync("links", "rules", "show", "autumn", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[]
            {
                "position,id,when,action,url,store_url,deeplink_path,interstitial",
                "1,ios,platform ios,app_or_store,," + RuleCommandSupport.IosStore + ",/campaign/autumn,auto",
                "2,android-sk,platform android · country SK,app_or_store,," + RuleCommandSupport.PlayStore + ",,auto",
                "3,default,everyone else,web," + LinkFixtures.TargetUrl + ",,,auto",
            },
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task An_unknown_slug_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, RuleCommandSupport.ListPath, HttpStatusCode.OK, LinkFixtures.Page());

        int exit = await cli.RunAsync("links", "rules", "show", "autumn");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal("✗ There is no link with the slug autumn.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task The_rules_group_lists_its_commands_in_help_order()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "rules", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        string[] names = { "show", "edit", "add", "remove", "move" };
        int[] positions = names
            .Select(name => Array.FindIndex(cli.StdoutLines, line => line.TrimStart().StartsWith(name + " ", StringComparison.Ordinal)))
            .ToArray();
        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order().ToArray(), positions);
        Assert.Contains(RuleCommands.Description, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_number_the_rules_and_mark_a_lone_rule()
    {
        List<RuleRow> rows = RuleRow.From(new[] { RuleSamples.Default() });

        RuleRow row = Assert.Single(rows);
        Assert.Equal(1, row.Position);
        Assert.True(row.OnlyRule);
        Assert.Equal(new[] { "#", "ID", "When", "Then" }, RuleRow.TableColumns.Select(column => column.Header));
        Assert.True(RuleRow.TableColumns[0].AlignRight);
        Assert.Equal("web", RuleRow.CsvColumns[3].Value(row));
        Assert.Equal("auto", RuleRow.CsvColumns[7].Value(row));
    }
}
