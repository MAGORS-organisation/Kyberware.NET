using System.Text.Json;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RuleDescriberTests
{
    [Fact]
    public void Default_rule_matches_everyone_else_or_everyone()
    {
        Assert.Equal("everyone else", RuleDescriber.DescribeCondition(null));
        Assert.Equal("everyone", RuleDescriber.DescribeCondition(null, onlyRule: true));
    }

    [Fact]
    public void Condition_without_constraints_matches_every_client()
    {
        Assert.Equal("every client", RuleDescriber.DescribeCondition(new RuleCondition { Country = [], OsVersion = new VersionPredicate() }));
    }

    [Fact]
    public void Condition_parts_are_joined_in_a_fixed_order()
    {
        RuleCondition when = new()
        {
            Ab = [new AbVariant { Variant = "B", Percent = 30 }, new AbVariant { Variant = "C", Percent = 20 }],
            TimeWindow = new TimeWindowPredicate
            {
                From = new DateTimeOffset(2026, 12, 24, 19, 0, 0, TimeSpan.FromHours(1)),
                To = new DateTimeOffset(2027, 1, 6, 0, 0, 0, TimeSpan.Zero),
                HoursUtc = [17, 9, 10, 11, 12, 13, 14, 15, 16],
                DaysOfWeekUtc = [5, 1, 2, 3, 4],
            },
            Channel = ["in_app_ig"],
            Language = ["sk"],
            Region = ["Bratislava Region", "Trnava Region"],
            Country = ["SK", "CZ"],
            AppVersion = new VersionPredicate { Eq = "2.1" },
            OsVersion = new VersionPredicate { Lt = "18", Gte = "17" },
            Platform = ["ios", "android"],
        };

        Assert.Equal(
            "platform ios, android · country SK, CZ · region Bratislava Region, Trnava Region · language sk · channel in_app_ig"
            + " · OS version >= 17, < 18 · app version = 2.1 · from 2026-12-24T18:00:00Z · until 2027-01-06T00:00:00Z"
            + " · hours 9-17 UTC · days Mon-Fri UTC · A/B B 30%, C 20%",
            RuleDescriber.DescribeCondition(when));
    }

    [Fact]
    public void A_condition_that_this_client_does_not_know_is_named()
    {
        // Without it, the rule would look as if it matched each client.
        RuleCondition? when = JsonSerializer.Deserialize<RuleCondition>("""{"weather":["rain"],"country":["US"],"tide":2}""", KyberwareJson.Default);
        RuleCondition? alone = JsonSerializer.Deserialize<RuleCondition>("""{"weather":["rain"]}""", KyberwareJson.Default);

        Assert.Equal("country US · unknown condition weather, tide", RuleDescriber.DescribeCondition(when));
        Assert.Equal("unknown condition weather", RuleDescriber.DescribeCondition(alone));
    }

    [Theory]
    [InlineData(new[] { 8, 12, 18 }, "hours 8, 12, 18 UTC")]
    [InlineData(new[] { 22, 23, 0, 1 }, "hours 0-1, 22-23 UTC")]
    [InlineData(new[] { 9, 9, 10 }, "hours 9-10 UTC")]
    [InlineData(new[] { 5 }, "hours 5 UTC")]
    [InlineData(new[] { 24, 23, -1 }, "hours -1, 23, 24 UTC")]
    public void Hours_collapse_runs_of_two_or_more(int[] hours, string expected)
    {
        RuleCondition when = new() { TimeWindow = new TimeWindowPredicate { HoursUtc = hours } };

        Assert.Equal(expected, RuleDescriber.DescribeCondition(when));
    }

    [Theory]
    [InlineData(new[] { 6, 0 }, "days Sun, Sat UTC")]
    [InlineData(new[] { 0, 1, 2, 3, 4, 5, 6 }, "days Sun-Sat UTC")]
    [InlineData(new[] { 3 }, "days Wed UTC")]
    [InlineData(new[] { 5, 6, 7 }, "days Fri-Sat, 7 UTC")]
    public void Days_use_short_english_names(int[] days, string expected)
    {
        RuleCondition when = new() { TimeWindow = new TimeWindowPredicate { DaysOfWeekUtc = days } };

        Assert.Equal(expected, RuleDescriber.DescribeCondition(when));
    }

    [Fact]
    public void Each_bound_operator_has_its_symbol()
    {
        RuleCondition when = new()
        {
            OsVersion = new VersionPredicate { Eq = "1", Gt = "2", Gte = "3", Lt = "4", Lte = "5" },
        };

        Assert.Equal("OS version = 1, > 2, >= 3, < 4, <= 5", RuleDescriber.DescribeCondition(when));
    }

    [Theory]
    [InlineData(RoutingActionKind.Web, InterstitialMode.Auto, "web https://example.com/web")]
    [InlineData(RoutingActionKind.AppOrStore, InterstitialMode.Auto, "app or store https://store.example.com")]
    [InlineData(RoutingActionKind.AppOrStore, InterstitialMode.Always, "app or store https://store.example.com · interstitial always")]
    [InlineData(RoutingActionKind.AppOrStore, InterstitialMode.Never, "app or store https://store.example.com · interstitial never")]
    [InlineData(RoutingActionKind.StoreOnly, InterstitialMode.Auto, "store https://store.example.com")]
    [InlineData(RoutingActionKind.AppOnly, InterstitialMode.Always, "app only")]
    [InlineData(RoutingActionKind.Block, InterstitialMode.Auto, "blocked")]
    public void Actions_are_described_with_their_target(RoutingActionKind action, InterstitialMode interstitial, string expected)
    {
        RuleAction then = new()
        {
            Action = action,
            Url = "https://example.com/web",
            StoreUrl = "https://store.example.com",
            Interstitial = interstitial,
        };

        Assert.Equal(expected, RuleDescriber.DescribeAction(then));
    }

    [Fact]
    public void Deep_link_path_is_added_to_any_action()
    {
        RuleAction then = new()
        {
            Action = RoutingActionKind.AppOrStore,
            StoreUrl = RuleSamples.IosStore,
            DeeplinkPath = "/campaign/autumn",
            Interstitial = InterstitialMode.Always,
        };

        Assert.Equal(
            "app or store https://apps.apple.com/app/id123456789 · interstitial always · deep link /campaign/autumn",
            RuleDescriber.DescribeAction(then));
        Assert.Equal("app only · deep link /open", RuleDescriber.DescribeAction(new RuleAction { Action = RoutingActionKind.AppOnly, DeeplinkPath = "/open" }));
    }

    [Fact]
    public void Describe_numbers_every_rule()
    {
        Assert.Equal(
            [
                "1. platform ios → app or store https://apps.apple.com/app/id123456789 · deep link /campaign/autumn",
                "2. platform android · country SK, CZ → app or store https://play.google.com/store/apps/details?id=com.example.shop",
                "3. everyone else → web https://shop.example.com/autumn",
            ],
            RuleDescriber.Describe(RuleSamples.Autumn()));
    }

    [Fact]
    public void Lone_default_rule_is_described_for_everyone()
    {
        Assert.Equal(["1. everyone → web https://shop.example.com/autumn"], RuleDescriber.Describe([RuleSamples.Default()]));
    }

    [Fact]
    public void Summary_names_the_first_conditional_rule()
    {
        Assert.Equal("none", RuleDescriber.Summary([]));
        Assert.Equal("web", RuleDescriber.Summary([RuleSamples.Default()]));
        Assert.Equal(
            "blocked",
            RuleDescriber.Summary([new RoutingRule { Id = "default", Then = new RuleAction { Action = RoutingActionKind.Block } }]));
        Assert.Equal("3 rules: ios → app or store", RuleDescriber.Summary(RuleSamples.Autumn()));
    }

    [Fact]
    public void Summary_labels_by_platforms_or_else_by_id()
    {
        RoutingRule[] byPlatforms =
        [
            new RoutingRule
            {
                Id = "apps",
                When = new RuleCondition { Platform = ["ios", "android"] },
                Then = new RuleAction { Action = RoutingActionKind.StoreOnly, StoreUrl = RuleSamples.IosStore },
            },
            RuleSamples.Default(),
        ];
        RoutingRule[] byId =
        [
            new RoutingRule
            {
                Id = "sk-only",
                When = new RuleCondition { Country = ["SK"] },
                Then = new RuleAction { Action = RoutingActionKind.AppOnly },
            },
            RuleSamples.Default(),
        ];

        Assert.Equal("2 rules: ios/android → store", RuleDescriber.Summary(byPlatforms));
        Assert.Equal("2 rules: sk-only → app", RuleDescriber.Summary(byId));
    }
}
