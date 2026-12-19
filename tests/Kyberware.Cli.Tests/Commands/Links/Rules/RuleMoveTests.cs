using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Rules;
using Kyberware.Cli.Tests.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Commands.Links.Rules;

public sealed class RuleMoveTests
{
    [Theory]
    [InlineData("android-sk", new[] { "--position", "1" }, new[] { "android-sk", "ios", "default" }, 1)]
    [InlineData("ios", new[] { "--position", "2" }, new[] { "android-sk", "ios", "default" }, 2)]
    [InlineData("android-sk", new[] { "--before", "ios" }, new[] { "android-sk", "ios", "default" }, 1)]
    [InlineData("ios", new[] { "--after", "android-sk" }, new[] { "android-sk", "ios", "default" }, 2)]
    [InlineData("ios", new[] { "--before", "default" }, new[] { "android-sk", "ios", "default" }, 2)]
    public async Task The_rule_moves_to_the_place_named(string id, string[] place, string[] expected, int position)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync([.. new[] { "links", "rules", "move", "autumn", id }, .. place]);

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = RuleCommandSupport.PatchBody(cli);
        Assert.Equal(expected, RuleCommandSupport.RuleIds(body));
        Assert.Equal("Rule \"" + id + "\" moved through the CLI.", RuleCommandSupport.Note(body));
        Assert.Equal(
            new[] { "✓ Rule \"" + id + "\" moved to position " + position.ToString(CultureInfo.InvariantCulture) + ", now version 4." },
            cli.StdoutLines);
        cli.AssertBearerOnEveryRequest();
    }

    [Theory]
    [InlineData("ios", new[] { "--position", "1" }, 1)]
    [InlineData("android-sk", new[] { "--after", "ios" }, 2)]
    [InlineData("ios", new[] { "--before", "android-sk" }, 1)]
    [InlineData("ios", new[] { "--before", "ios" }, 1)]
    public async Task A_rule_already_in_place_sends_nothing(string id, string[] place, int position)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync([.. new[] { "links", "rules", "move", "autumn", id }, .. place]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[] { "· Rule \"" + id + "\" is already rule " + position.ToString(CultureInfo.InvariantCulture) + "." },
            cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Json_without_a_move_prints_the_link_as_it_is()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "move", "autumn", "ios", "--position", "1", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.LinkId, JsonNode.Parse(cli.Stdout)!["id"]!.GetValue<string>());
        Assert.Equal(new[] { "· Rule \"ios\" is already rule 1." }, cli.StderrLines);
    }

    [Theory]
    [InlineData("default", new[] { "--position", "1" }, ExitCodes.Usage, "✗ The default rule stays last and cannot be moved.")]
    [InlineData("ios", new[] { "--position", "3" }, ExitCodes.Usage, "✗ Position 3 is after the default rule, which must stay last. Use a position from 1 to 2.")]
    [InlineData("ios", new[] { "--after", "default" }, ExitCodes.Usage, "✗ Position 3 is after the default rule, which must stay last. Use a position from 1 to 2.")]
    [InlineData("ios", new[] { "--position", "0" }, ExitCodes.Usage, "✗ Position 0 is not a rule position. Use a position from 1 to 2.")]
    [InlineData("nope", new[] { "--position", "1" }, ExitCodes.NotFound, "✗ The link has no rule with the id nope.")]
    [InlineData("ios", new[] { "--before", "nope" }, ExitCodes.NotFound, "✗ The link has no rule with the id nope.")]
    public async Task Places_the_rules_cannot_take_are_refused(string id, string[] place, int code, string message)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync([.. new[] { "links", "rules", "move", "autumn", id }, .. place]);

        Assert.Equal(code, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task An_unknown_rule_names_the_command_that_lists_the_ids()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync("links", "rules", "move", "autumn", "nope", "--position", "1");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal("  `kyberware links rules show autumn` lists the ids.", cli.StderrLines[1]);
    }

    [Theory]
    [InlineData(new string[] { "--position", "1", "--before", "ios" }, "✗ Use either --position or --before, not both.")]
    [InlineData(new string[] { "--before", "ios", "--after", "ios" }, "✗ Use either --before or --after, not both.")]
    [InlineData(new string[] { "--note", "x" }, "✗ Name the new place of the rule with --position, --before or --after.")]
    public async Task Exactly_one_place_option_is_needed(string[] options, string message)
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync([.. new[] { "links", "rules", "move", "autumn", "android-sk" }, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(new[] { message }, cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task The_note_option_replaces_the_default_note()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);
        RuleCommandSupport.EchoPatch(cli);

        int exit = await cli.RunAsync("links", "rules", "move", "autumn", "android-sk", "--position", "1", "--note", "Android first");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Android first", RuleCommandSupport.Note(RuleCommandSupport.PatchBody(cli)));
    }

    [Fact]
    public void The_target_index_counts_without_the_moved_rule()
    {
        RoutingRule[] rules =
        [
            RuleSamples.Web("a", new RuleCondition { Platform = ["ios"] }),
            RuleSamples.Web("b", new RuleCondition { Platform = ["android"] }),
            RuleSamples.Web("c", new RuleCondition { Platform = ["desktop"] }),
            RuleSamples.Default(),
        ];

        Assert.Equal(2, RuleMoveCommand.TargetIndex(rules, 0, (null, null, "c"), "autumn"));
        Assert.Equal(1, RuleMoveCommand.TargetIndex(rules, 0, (null, "c", null), "autumn"));
        Assert.Equal(0, RuleMoveCommand.TargetIndex(rules, 2, (1, null, null), "autumn"));
        Assert.Equal(2, RuleMoveCommand.TargetIndex(rules, 0, (null, "default", null), "autumn"));
    }
}
