using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RuleProblemFormatterTests
{
    [Theory]
    [InlineData("rules[1].when.country[0]", 14, "Rule 2 \"android-sk-cz\" · when.country[0] (line 14): Message.")]
    [InlineData("rules[0].then.store_url", 9, "Rule 1 \"ios\" · then.store_url (line 9): Message.")]
    [InlineData("rules[2]", 20, "Rule 3 \"default\" (line 20): Message.")]
    [InlineData("rules[5].id", 30, "Rule 6 · id (line 30): Message.")]
    [InlineData("rules", 1, "Rules (line 1): Message.")]
    [InlineData("target_url", 3, "target_url (line 3): Message.")]
    public void Locations_name_the_rule_by_number_and_id(string path, int line, string expected)
    {
        RuleProblem problem = new(path, "Message.", line, 5, RuleProblemSource.Lint);

        Assert.Equal(expected, RuleProblemFormatter.Format(problem, RuleSamples.Autumn()));
    }

    [Theory]
    [InlineData("rules[1].when.country[0]", "Rule 2 · when.country[0]: Message.")]
    [InlineData("rules", "Rules: Message.")]
    [InlineData("target_url", "target_url: Message.")]
    [InlineData("", "Rules: Message.")]
    public void Unknown_line_and_unknown_rules_are_left_out(string path, string expected)
    {
        Assert.Equal(expected, RuleProblemFormatter.Format(new RuleProblem(path, "Message.", null, null, RuleProblemSource.Shape), null));
    }

    [Fact]
    public void Blank_id_is_left_out()
    {
        RoutingRule[] rules = [RuleSamples.Default(id: " ")];

        Assert.Equal(
            "Rule 1 · then.url: Message.",
            RuleProblemFormatter.Format(new RuleProblem("rules[0].then.url", "Message.", null, null, RuleProblemSource.Validator), rules));
    }

    [Fact]
    public void Line_offset_shifts_the_line_number()
    {
        RuleProblem problem = new("rules[0]", "Message.", 7, 1, RuleProblemSource.Shape);

        Assert.Equal("Rule 1 \"ios\" (line 10): Message.", RuleProblemFormatter.Format(problem, RuleSamples.Autumn(), lineOffset: 3));
        Assert.Equal("Rule 1 \"ios\" (line 5): Message.", RuleProblemFormatter.Format(problem, RuleSamples.Autumn(), -2));
    }

    [Fact]
    public void User_values_cannot_break_the_line_or_reach_the_terminal_as_control_characters()
    {
        RoutingRule[] rules = [RuleSamples.Default(id: "evil\nid\u001B[31m")];
        RuleProblem problem = new("rules[0].then", "Value \"a\x2028b\" is bad.", 2, 1, RuleProblemSource.Lint);

        string line = RuleProblemFormatter.Format(problem, rules);

        Assert.Equal("Rule 1 \"evil\xFFFDid\xFFFD[31m\" · then (line 2): Value \"a\xFFFDb\" is bad.", line);
    }

    [Fact]
    public void Key_holding_a_line_break_stays_on_one_line()
    {
        RulesParseResult parsed = RulesYaml.Read("rules:\n  - id: a\n    \"col\\nour\\u001B\": red\n    then: {action: web}\n");

        string line = RuleProblemFormatter.Format(Assert.Single(parsed.Problems), parsed.Rules);

        Assert.Equal(
            "Rule 1 · col\xFFFDour\xFFFD (line 3): Unknown field \"col\xFFFDour\xFFFD\". Allowed here: id, when, then.",
            line);
        Assert.DoesNotContain("\n", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Problems_sort_by_rule_then_position_with_whole_list_problems_first_and_other_paths_last()
    {
        RuleProblem[] problems =
        [
            new("target_url", "a", null, null, RuleProblemSource.Server),
            new("rules[1].then.url", "b", 12, 3, RuleProblemSource.Validator),
            new("rules[1].when.country[0]", "c", 10, 5, RuleProblemSource.Lint),
            new("rules[0].id", "d", null, null, RuleProblemSource.Validator),
            new("rules", "e", 1, 1, RuleProblemSource.Validator),
            new("rules[0].then", "f", null, null, RuleProblemSource.Lint),
            new("rules[10]", "g", 2, 1, RuleProblemSource.Shape),
            new("rules[1].when.country[0]", "h", 10, 2, RuleProblemSource.Lint),
        ];

        IReadOnlyList<RuleProblem> sorted = RuleProblemFormatter.Sort(problems);

        Assert.Equal(["e", "d", "f", "h", "c", "b", "g", "a"], sorted.Select(problem => problem.Message));
    }

    [Theory]
    [InlineData("rules[3].when.ab[0].percent", true, 3, "when.ab[0].percent")]
    [InlineData("rules[12]", true, 12, "")]
    [InlineData("rules", false, -1, "")]
    [InlineData("rules[x].id", false, -1, "")]
    [InlineData("rules[3", false, -1, "")]
    [InlineData("routing_rules[0]", false, -1, "")]
    public void Rule_paths_split_into_index_and_rest(string path, bool expected, int index, string rest)
    {
        bool split = RuleProblemFormatter.TrySplitRulePath(path, out int actualIndex, out string actualRest);

        Assert.Equal(expected, split);
        Assert.Equal(index, actualIndex);
        Assert.Equal(rest, actualRest);
    }
}
