using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Rules;
using Kyberware.Cli.Tests.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Commands.Links.Rules;

public sealed class RuleRemoveTests
{
    [Fact]
    public async Task Yes_removes_the_rule_by_its_id_without_asking()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "ios", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = RuleCommandSupport.PatchBody(cli);
        Assert.Equal(new[] { "android-sk", "default" }, RuleCommandSupport.RuleIds(body));
        Assert.Equal("Rule \"ios\" removed through the CLI.", RuleCommandSupport.Note(body));
        Assert.True(Guid.TryParseExact(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)[0].Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(new[] { "✓ Rule \"ios\" removed, now version 4." }, cli.StdoutLines);
        Assert.Empty(cli.Prompt.Questions);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_position_names_the_rule_and_the_question_says_which_one()
    {
        using CliHarness cli = new() { Interactive = true };
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "--position", "2", "--note", "Slovakia ended");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(new[] { "Remove rule \"android-sk\" (rule 2 of 3) from go.example.com/autumn?" }, cli.Prompt.Questions);
        JsonObject body = RuleCommandSupport.PatchBody(cli);
        Assert.Equal(new[] { "ios", "default" }, RuleCommandSupport.RuleIds(body));
        Assert.Equal("Slovakia ended", RuleCommandSupport.Note(body));
        Assert.Equal(new[] { "✓ Rule \"android-sk\" removed, now version 4." }, cli.StdoutLines);
    }

    [Fact]
    public async Task Declining_keeps_the_rule_and_json_prints_the_link_as_it_is()
    {
        using CliHarness cli = new() { Interactive = true };
        await RuleCommandSupport.SeedLinkAsync(cli);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "ios", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(new[] { "· Rule \"ios\" was kept." }, cli.StderrLines);
        JsonNode link = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(3, link["routing_rules"]!.AsArray().Count);
        Assert.Equal(3, link["version"]!.GetValue<int>());
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Without_a_terminal_and_without_yes_nothing_is_removed()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "ios");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            new[]
            {
                "✗ Removing rule \"ios\" from go.example.com/autumn needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to remove it without asking.",
            },
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task The_rule_has_to_be_named()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(new[] { "✗ Name the rule by its id or with --position." }, cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task The_rule_is_named_by_its_id_or_its_position_not_both()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "ios", "--position", "1", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(new[] { "✗ Name the rule by its id or with --position." }, cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData(new[] { "IOS" }, "✗ The link has no rule with the id IOS.")]
    [InlineData(new[] { "--position", "7" }, "✗ The link has no rule 7; it has 3.")]
    [InlineData(new[] { "--position", "0" }, "✗ The link has no rule 0; it has 3.")]
    public async Task An_unknown_rule_is_not_found(string[] naming, string message)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync([.. new[] { "links", "rules", "remove", "autumn", "--yes" }, .. naming]);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(new[] { message, "  `kyberware links rules show autumn` lists the ids." }, cli.StderrLines);
    }

    [Fact]
    public async Task The_default_rule_cannot_be_removed()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "default", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            "✗ The default rule cannot be removed: every link needs one. Change it with `kyberware links rules edit autumn`.",
            cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_quarantined_link_is_refused_before_the_question()
    {
        using CliHarness cli = new() { Interactive = true };
        JsonObject link = RuleCommandSupport.Link();
        link["quarantined_at"] = "2026-11-30T10:00:00+00:00";
        await RuleCommandSupport.SeedLinkAsync(cli, link);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "ios");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Equal("✗ Link go.example.com/autumn is quarantined, so it cannot be changed.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_write_conflict_removes_the_rule_from_the_rules_read_again()
    {
        using CliHarness cli = new();
        JsonArray fresh = RuleCommandSupport.ThreeRules();
        fresh.RemoveAt(1);
        await RuleCommandSupport.SeedLinkAsync(cli, byId: RuleCommandSupport.Link(fresh, version: 5));
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"),
            () => RuleCommandSupport.Echo(cli, 6));

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "ios", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        List<JsonObject> bodies = RuleCommandSupport.PatchBodies(cli);
        Assert.Equal(new[] { "android-sk", "default" }, RuleCommandSupport.RuleIds(bodies[0]));
        Assert.Equal(new[] { "default" }, RuleCommandSupport.RuleIds(bodies[1]));
        Assert.Equal(new[] { "✓ Rule \"ios\" removed, now version 6." }, cli.StdoutLines);
    }

    [Fact]
    public async Task A_changed_version_meanwhile_is_reported()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli, version: 8);

        int exit = await cli.RunAsync("links", "rules", "remove", "autumn", "ios", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[]
            {
                "! The link changed on the server while this command ran (version 3 → 8). Check that nothing was overwritten with `kyberware links versions autumn`.",
            },
            cli.StderrLines);
    }

    [Fact]
    public void Locate_counts_positions_from_one()
    {
        RoutingRule[] rules = [RuleSamples.Web("a", new RuleCondition { Platform = ["ios"] }), RuleSamples.Default()];

        Assert.Equal(1, RuleRemoveCommand.Locate(rules, null, 2, "autumn"));
        Assert.Equal(0, RuleRemoveCommand.Locate(rules, "a", null, "autumn"));
    }
}
