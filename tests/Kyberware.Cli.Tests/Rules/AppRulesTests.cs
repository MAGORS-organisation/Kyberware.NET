using Kyberware.Cli.Apps;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class AppRulesTests
{
    private static readonly Guid IosId = Guid.Parse("3f2b8c1e-0000-4000-8000-0000000000a1");

    private static readonly Guid AndroidId = Guid.Parse("3f2b8c1e-0000-4000-8000-0000000000a2");

    [Theory]
    [InlineData("ios", "com.example.shop", "123456789", null, "https://apps.apple.com/app/id123456789")]
    [InlineData("ios", "com.example.shop", "id123456789", null, "https://apps.apple.com/app/id123456789")]
    [InlineData("ios", "com.example.shop", " ID42 ", null, "https://apps.apple.com/app/id42")]
    [InlineData("ios", "com.example.shop", "123", " https://apps.apple.com/sk/app/shop/id123 ", "https://apps.apple.com/sk/app/shop/id123")]
    [InlineData("android", "com.example.shop", null, null, "https://play.google.com/store/apps/details?id=com.example.shop")]
    [InlineData("android", "com.example shop&x", null, null, "https://play.google.com/store/apps/details?id=com.example%20shop%26x")]
    [InlineData("Android", "com.example.shop", null, "https://play.google.com/store/apps/details?id=com.example.shop&hl=sk", "https://play.google.com/store/apps/details?id=com.example.shop&hl=sk")]
    public void Store_url_comes_from_the_app(string platform, string bundleId, string? storeId, string? storeUrl, string expected)
    {
        Assert.Equal(expected, AppRules.StoreUrl(RuleSamples.App(platform, bundleId, storeId, storeUrl)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("shop")]
    [InlineData("id")]
    public void Ios_app_without_a_store_url_or_numeric_store_id_is_refused(string? storeId)
    {
        AppResponse app = RuleSamples.App("ios", "com.example.shop", storeId, id: IosId);

        CliException exception = Assert.Throws<CliException>(() => AppRules.StoreUrl(app));

        Assert.Null(AppRules.TryStoreUrl(app));
        Assert.Equal(ExitCodes.InvalidData, exception.ExitCode);
        Assert.Equal("The iOS app com.example.shop has no store URL, so a rule cannot send visitors to the App Store.", exception.Message);
        Assert.Equal("Set its store URL with `kyberware apps edit 3f2b8c1e-0000-4000-8000-0000000000a1 --store-url <url>`.", exception.Hint);
    }

    [Theory]
    [InlineData("12a")]
    [InlineData("id 42")]
    [InlineData("\u0661\u0662")]
    public void Ios_store_ids_follow_the_numeric_app_store_id_rule(string storeId)
    {
        AppResponse app = RuleSamples.App("ios", "com.example.shop", storeId, id: IosId);

        Assert.Null(AppInputs.NumericAppStoreId(storeId));
        Assert.Throws<CliException>(() => AppRules.StoreUrl(app));
    }

    [Fact]
    public void With_default_rule_puts_the_web_rule_to_the_target_after_the_app_rules()
    {
        IReadOnlyList<RoutingRule> built = AppRules.BuildAll(
        [
            RuleSamples.App("android", "com.example.shop", id: AndroidId),
            RuleSamples.App("ios", "com.example.shop", "1", id: IosId),
        ]);

        IReadOnlyList<RoutingRule> rules = AppRules.WithDefaultRule(built, RuleSamples.Target);

        Assert.Equal([AppRules.IosRuleId, AppRules.AndroidRuleId, AppRules.DefaultRuleId], rules.Select(rule => rule.Id));
        Assert.Same(built[0], rules[0]);
        Assert.True(RuleEquality.SameRule(RuleSamples.Default(), rules[2]));
        Assert.Null(rules[2].When);
        Assert.Equal(RoutingActionKind.Web, rules[2].Then.Action);
        Assert.Equal(RuleSamples.Target, rules[2].Then.Url);
        Assert.Equal("default", AppRules.DefaultRuleId);
    }

    [Fact]
    public void With_default_rule_alone_is_the_default_rule()
    {
        RoutingRule rule = Assert.Single(AppRules.WithDefaultRule([], "https://example.com/page"));

        Assert.Equal("default", rule.Id);
        Assert.Equal("https://example.com/page", rule.Then.Url);
    }

    [Fact]
    public void Build_makes_an_app_or_store_rule_for_the_platform()
    {
        RoutingRule ios = AppRules.Build(RuleSamples.App("ios", "com.example.shop", "123456789"));
        RoutingRule android = AppRules.Build(RuleSamples.App("android", "com.example.shop"));

        Assert.True(RuleEquality.SameRule(
            new RoutingRule
            {
                Id = "app-ios",
                When = new RuleCondition { Platform = ["ios"] },
                Then = new RuleAction { Action = RoutingActionKind.AppOrStore, StoreUrl = "https://apps.apple.com/app/id123456789" },
            },
            ios));
        Assert.Equal(AppRules.AndroidRuleId, android.Id);
        Assert.Equal(["android"], android.When!.Platform!);
        Assert.Equal(RuleSamples.PlayStore, android.Then.StoreUrl);
    }

    [Fact]
    public void Build_all_puts_ios_first_and_counts_the_same_app_once()
    {
        AppResponse ios = RuleSamples.App("ios", "com.example.shop", "1", id: IosId);
        AppResponse android = RuleSamples.App("android", "com.example.shop", id: AndroidId);

        IReadOnlyList<RoutingRule> rules = AppRules.BuildAll([android, ios, android]);

        Assert.Equal([AppRules.IosRuleId, AppRules.AndroidRuleId], rules.Select(rule => rule.Id));
    }

    [Fact]
    public void Two_apps_of_one_platform_are_refused()
    {
        AppResponse first = RuleSamples.App("ios", "com.example.shop", "1", id: IosId);
        AppResponse second = RuleSamples.App("ios", "com.example.lite", "2", id: AndroidId);

        CliException exception = Assert.Throws<CliException>(() => AppRules.BuildAll([first, second]));

        Assert.Equal(ExitCodes.Usage, exception.ExitCode);
        Assert.Equal("Two iOS apps were given (com.example.shop, com.example.lite); a link can send iOS visitors to only one app.", exception.Message);
    }

    [Fact]
    public void Two_android_apps_are_refused_with_the_android_wording()
    {
        AppResponse first = RuleSamples.App("android", "com.example.shop", id: IosId);
        AppResponse second = RuleSamples.App("android", "com.example.lite", id: AndroidId);

        CliException exception = Assert.Throws<CliException>(() => AppRules.BuildAll([first, second]));

        Assert.Equal(
            "Two Android apps were given (com.example.shop, com.example.lite); a link can send Android visitors to only one app.",
            exception.Message);
    }

    [Fact]
    public void App_of_another_platform_cannot_be_a_rule()
    {
        CliException exception = Assert.Throws<CliException>(() => AppRules.Build(RuleSamples.App("web", "com.example.shop")));

        Assert.Equal(ExitCodes.InvalidData, exception.ExitCode);
    }

    [Fact]
    public void Merge_replaces_rules_in_place_and_puts_new_ones_on_top()
    {
        RoutingRule oldIos = new()
        {
            Id = AppRules.IosRuleId,
            When = new RuleCondition { Platform = ["ios"] },
            Then = new RuleAction { Action = RoutingActionKind.AppOrStore, StoreUrl = "https://apps.apple.com/app/id1" },
        };
        RoutingRule sk = RuleSamples.Web("sk", new RuleCondition { Country = ["SK"] });
        RoutingRule[] existing = [sk, oldIos, RuleSamples.Default()];
        IReadOnlyList<RoutingRule> built = AppRules.BuildAll(
        [
            RuleSamples.App("ios", "com.example.shop", "123456789", id: IosId),
            RuleSamples.App("android", "com.example.shop", id: AndroidId),
        ]);

        IReadOnlyList<RoutingRule> merged = AppRules.Merge(existing, built);

        Assert.Equal([AppRules.AndroidRuleId, "sk", AppRules.IosRuleId, "default"], merged.Select(rule => rule.Id));
        Assert.Equal(RuleSamples.IosStore, merged[2].Then.StoreUrl);
        Assert.Same(sk, merged[1]);
    }

    [Fact]
    public void Merge_into_the_default_rule_alone_puts_ios_before_android()
    {
        IReadOnlyList<RoutingRule> built = AppRules.BuildAll(
        [
            RuleSamples.App("android", "com.example.shop", id: AndroidId),
            RuleSamples.App("ios", "com.example.shop", "1", id: IosId),
        ]);

        IReadOnlyList<RoutingRule> merged = AppRules.Merge([RuleSamples.Default()], built);

        Assert.Equal([AppRules.IosRuleId, AppRules.AndroidRuleId, "default"], merged.Select(rule => rule.Id));
    }

    [Fact]
    public void Retarget_moves_only_catch_all_web_rules_that_followed_the_target()
    {
        RoutingRule[] rules =
        [
            RuleSamples.Web("conditional", new RuleCondition { Country = ["SK"] }, RuleSamples.Target),
            new RoutingRule { Id = "store", Then = new RuleAction { Action = RoutingActionKind.StoreOnly, StoreUrl = RuleSamples.Target } },
            RuleSamples.Default(" https://shop.example.com/autumn ", "default"),
            RuleSamples.Default("https://shop.example.com/other", "other"),
        ];

        IReadOnlyList<RoutingRule> moved = AppRules.Retarget(rules, "https://shop.example.com/autumn ", "https://shop.example.com/winter");

        Assert.Equal(
            [RuleSamples.Target, null, "https://shop.example.com/winter", "https://shop.example.com/other"],
            moved.Select(rule => rule.Then.Url));
        Assert.Same(rules[0], moved[0]);
        Assert.Same(rules[3], moved[3]);
    }
}
