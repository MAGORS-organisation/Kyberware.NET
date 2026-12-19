using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RuleDiffTests
{
    [Fact]
    public void Same_rules_are_equal_whatever_the_instances()
    {
        Assert.True(RuleEquality.Same(RuleSamples.Autumn(), RuleSamples.Autumn()));
        Assert.True(RuleEquality.Same([], []));
    }

    [Fact]
    public void Any_difference_in_the_stored_json_makes_rules_differ()
    {
        RoutingRule[] before = RuleSamples.Autumn();
        RoutingRule[] reordered = [before[1], before[0], before[2]];
        RoutingRule[] changedUrl = [before[0], before[1], RuleSamples.Default("https://shop.example.com/winter")];
        RoutingRule[] explicitInterstitial =
        [
            before[0] with { Then = before[0].Then with { Interstitial = InterstitialMode.Always } },
            before[1],
            before[2],
        ];
        RoutingRule[] emptyList =
        [
            before[0] with { When = before[0].When! with { Country = [] } },
            before[1],
            before[2],
        ];

        Assert.False(RuleEquality.Same(before, reordered));
        Assert.False(RuleEquality.Same(before, changedUrl));
        Assert.False(RuleEquality.Same(before, explicitInterstitial));
        Assert.False(RuleEquality.Same(before, emptyList));
        Assert.False(RuleEquality.Same(before, before[..2]));
        Assert.True(RuleEquality.SameRule(before[2], RuleSamples.Default()));
        Assert.False(RuleEquality.SameRule(before[0], before[1]));
    }

    [Fact]
    public void Nothing_changed_gives_no_lines()
    {
        Assert.Empty(RuleDiff.Describe(RuleSamples.Autumn(), RuleSamples.Autumn()));
    }

    [Fact]
    public void Added_changed_and_removed_rules_are_listed_by_id()
    {
        RoutingRule[] before = RuleSamples.Autumn();
        RoutingRule[] after =
        [
            RuleSamples.Web("huawei", new RuleCondition { Platform = ["android"], Country = ["CN"] }),
            before[0] with { Then = before[0].Then with { DeeplinkPath = "/campaign/winter" } },
            before[2],
        ];

        Assert.Equal(
            ["Added rule \"huawei\".", "Changed rule \"ios\".", "Removed rule \"android-sk-cz\"."],
            RuleDiff.Describe(before, after));
    }

    [Fact]
    public void Moving_rules_is_reported_once()
    {
        RoutingRule[] before = RuleSamples.Autumn();
        RoutingRule[] after = [before[1], before[0], before[2]];

        Assert.Equal(["Changed the order of the rules."], RuleDiff.Describe(before, after));
    }

    [Fact]
    public void Removing_a_rule_does_not_count_as_reordering()
    {
        RoutingRule[] before = RuleSamples.Autumn();

        Assert.Equal(["Removed rule \"ios\"."], RuleDiff.Describe(before, [before[1], before[2]]));
    }
}
