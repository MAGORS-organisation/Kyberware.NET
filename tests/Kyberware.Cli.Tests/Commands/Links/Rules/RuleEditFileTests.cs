using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Rules;

namespace Kyberware.Cli.Tests.Commands.Links.Rules;

public sealed class RuleEditFileTests
{
    /// <summary>The fixture rules with the second rule for CZ instead of SK; line 11 holds the country.</summary>
    private const string CzechRules = """
        rules:
          - id: ios
            when:
              platform: [ios]
            then:
              action: app_or_store
              store_url: https://apps.apple.com/app/id123456789
          - id: android-sk
            when:
              platform: [android]
              country: [CZ]
            then:
              action: app_or_store
              store_url: https://play.google.com/store/apps/details?id=com.example.shop
          - id: default
            then:
              action: web
              url: https://shop.example.com/autumn
        """;

    [Fact]
    public async Task A_file_with_changed_rules_is_sent_with_the_default_note_and_reported()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        string path = cli.WriteFile("rules.yaml", CzechRules);

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = RuleCommandSupport.PatchBody(cli);
        Assert.Equal(new[] { "ios", "android-sk", "default" }, RuleCommandSupport.RuleIds(body));
        Assert.Equal("CZ", RuleCommandSupport.SentRule(body, "android-sk")["when"]!["country"]![0]!.GetValue<string>());
        Assert.Equal(RuleEditCommand.DefaultNote, RuleCommandSupport.Note(body));
        Assert.True(Guid.TryParseExact(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)[0].Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(
            new[]
            {
                "✓ Routing rules of go.example.com/autumn saved, now version 4.",
                "· Changed rule \"android-sk\".",
                "· Check them: `kyberware links test autumn --preset android-chrome --country CZ`",
            },
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Standard_input_with_a_byte_order_mark_is_read_and_the_note_is_sent()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.StdinBytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(CzechRules)];

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", "-", "--note", "Czech campaign");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Czech campaign", RuleCommandSupport.Note(RuleCommandSupport.PatchBody(cli)));
    }

    [Fact]
    public async Task The_same_rules_send_nothing_and_json_prints_the_link_as_it_is()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        string path = cli.WriteFile("rules.yaml", CzechRules.Replace("[CZ]", "[SK]", StringComparison.Ordinal));

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.Equal(new[] { "· The rules did not change, so nothing was saved." }, cli.StderrLines);
        JsonNode link = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(LinkFixtures.LinkId, link["id"]!.GetValue<string>());
        Assert.Equal(3, link["version"]!.GetValue<int>());
    }

    [Fact]
    public async Task Json_after_a_save_is_the_link_the_server_returned()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli, version: 7);
        string path = cli.WriteFile("rules.yaml", CzechRules);

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(7, JsonNode.Parse(cli.Stdout)!["version"]!.GetValue<int>());
        Assert.Contains("✓ Routing rules of go.example.com/autumn saved, now version 7.", cli.StderrLines);
    }

    [Fact]
    public async Task A_value_that_never_matches_stops_the_save_with_the_line_of_the_file()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        string path = cli.WriteFile("rules.yaml", CzechRules.Replace("[CZ]", "[CZE]", StringComparison.Ordinal));

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            new[]
            {
                "✗ The rules in " + path + " are not valid:",
                "  Rule 2 \"android-sk\" · when.country[0] (line 11): \"CZE\" is not an ISO 3166-1 alpha-2 country code such as \"SK\". Use CZ.",
            },
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task An_empty_list_is_refused_because_it_would_reset_the_rules()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        string path = cli.WriteFile("rules.yaml", "rules: []\n");

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The rules in " + path + " are not valid:", cli.StderrLines[0]);
        Assert.StartsWith("  Rules (line 1): The list holds no rules.", cli.StderrLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_yaml_error_on_standard_input_names_standard_input()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        cli.StdinBytes = Encoding.UTF8.GetBytes("rules:\n  - id: [unclosed\n");

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", "-");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The rules in standard input are not valid:", cli.StderrLines[0]);
    }

    [Fact]
    public async Task Advice_is_printed_as_a_warning_and_the_rules_are_saved()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        string text = CzechRules.Replace("      country: [CZ]", "      country: [CZ]\n      language: [sk-SK]", StringComparison.Ordinal);
        string path = cli.WriteFile("rules.yaml", text);

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.Success, exit);
        string warning = Assert.Single(cli.StderrLines);
        Assert.StartsWith("! Rule 2 \"android-sk\" · when.language[0] (line 12): Only the language part counts", warning, StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_rule_problem_from_the_server_is_shown_with_the_line_of_the_file()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                "The request is not valid.",
                new Dictionary<string, string[]> { ["routing_rules[1].then.store_url"] = ["The store URL is not allowed."] }));
        string path = cli.WriteFile("rules.yaml", CzechRules);

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            new[]
            {
                "✗ The rules in " + path + " are not valid:",
                "  Rule 2 \"android-sk\" · then.store_url (line 14): The store URL is not allowed.",
            },
            cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_stored_target_names_the_command_that_changes_it()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(
                HttpStatusCode.UnprocessableEntity,
                "unsafe-target",
                "The target is not safe.",
                new Dictionary<string, string[]> { ["target_url"] = ["The target is on a blocklist."] }));
        string path = cli.WriteFile("rules.yaml", CzechRules);

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.StartsWith("✗ ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Contains(
            "  The link's stored target URL no longer passes the safety check. Change it with `kyberware links edit autumn --target-url <url>`.",
            cli.StderrLines);
    }

    [Fact]
    public async Task A_write_conflict_is_not_retried()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"));
        string path = cli.WriteFile("rules.yaml", CzechRules);

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_missing_file_is_a_usage_error()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        string path = Path.Combine(cli.ScratchPath, "missing.yaml");

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ The file " + path + " does not exist.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_quarantined_link_is_refused()
    {
        using CliHarness cli = new();
        JsonObject link = RuleCommandSupport.Link();
        link["quarantined_at"] = "2026-11-30T10:00:00+00:00";
        await RuleCommandSupport.SeedLinkAsync(cli, link);
        string path = cli.WriteFile("rules.yaml", CzechRules);

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", path);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ Link go.example.com/autumn is quarantined, so it cannot be changed.", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }
}
