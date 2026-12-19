using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RuleConditionParsersTests
{
    [Fact]
    public void Bounds_read_every_operator_and_a_bare_version_as_equal()
    {
        VersionPredicate predicate = RuleConditionParsers.ParseBounds("--os-version", [">=17,<18.2", " >1 ", "<=19"]);

        Assert.Equal(new VersionPredicate { Gte = "17", Lt = "18.2", Gt = "1", Lte = "19" }, predicate);
        Assert.Equal(new VersionPredicate { Eq = "2.1" }, RuleConditionParsers.ParseBounds("app-version", ["2.1"]));
        Assert.Equal(new VersionPredicate { Eq = "3" }, RuleConditionParsers.ParseBounds("app-version", ["=3"]));
    }

    [Theory]
    [InlineData("--os-version", ">=abc", "--os-version takes bounds such as >=17 or >=17,<18.2.")]
    [InlineData("os-version", ">=", "--os-version takes bounds such as >=17 or >=17,<18.2.")]
    [InlineData("app-version", ">=17,>=18", "--app-version takes bounds such as >=17 or >=17,<18.2.")]
    [InlineData("app-version", "==17", "--app-version takes bounds such as >=17 or >=17,<18.2.")]
    [InlineData("app-version", " , ", "--app-version takes bounds such as >=17 or >=17,<18.2.")]
    public void Unreadable_bounds_are_usage_errors(string option, string value, string message)
    {
        AssertUsage(message, () => RuleConditionParsers.ParseBounds(option, [value]));
    }

    [Fact]
    public void Hours_read_items_and_ranges_sorted_without_repeats()
    {
        Assert.Equal([8, 9, 10, 11, 12, 18], RuleConditionParsers.ParseHours(["12,9-11", "8", "18,10"]));
        Assert.Equal([0, 23], RuleConditionParsers.ParseHours(["23", "0"]));
    }

    [Theory]
    [InlineData("24")]
    [InlineData("-1")]
    [InlineData("17-9")]
    [InlineData("9-")]
    [InlineData("nine")]
    [InlineData("")]
    public void Unreadable_hours_are_usage_errors(string value)
    {
        AssertUsage("--hours takes UTC hours from 0 to 23, for example 9-17 or 8,12,18.", () => RuleConditionParsers.ParseHours([value]));
    }

    [Fact]
    public void Days_read_names_numbers_and_ranges()
    {
        Assert.Equal([1, 2, 3, 4, 5], RuleConditionParsers.ParseDays(["mon-fri"]));
        Assert.Equal([0, 6], RuleConditionParsers.ParseDays(["SAT,Sun"]));
        Assert.Equal([0, 1, 2], RuleConditionParsers.ParseDays(["0-2"]));
        Assert.Equal([3, 4], RuleConditionParsers.ParseDays(["wednesday", "Thu"]));
    }

    [Theory]
    [InlineData("fri-mon")]
    [InlineData("7")]
    [InlineData("weekend")]
    [InlineData("mon-")]
    public void Unreadable_days_are_usage_errors(string value)
    {
        AssertUsage("--days takes days such as mon-fri or sat,sun (or 0-6, where 0 is Sunday).", () => RuleConditionParsers.ParseDays([value]));
    }

    [Fact]
    public void Ab_reads_variant_and_percent_in_order()
    {
        AbVariant[] variants = RuleConditionParsers.ParseAb(["B=30", " C = 20% ,control=50"]);

        Assert.Equal(
            [
                new AbVariant { Variant = "B", Percent = 30 },
                new AbVariant { Variant = "C", Percent = 20 },
                new AbVariant { Variant = "control", Percent = 50 },
            ],
            variants);
    }

    [Theory]
    [InlineData("B")]
    [InlineData("=30")]
    [InlineData("B=")]
    [InlineData("B=thirty")]
    [InlineData("B=-5")]
    [InlineData(",")]
    public void Unreadable_ab_is_a_usage_error(string value)
    {
        AssertUsage("--ab needs variant=percent, for example --ab B=30.", () => RuleConditionParsers.ParseAb([value]));
    }

    [Theory]
    [InlineData("web", RoutingActionKind.Web)]
    [InlineData("app-or-store", RoutingActionKind.AppOrStore)]
    [InlineData("app_or_store", RoutingActionKind.AppOrStore)]
    [InlineData("Store-Only", RoutingActionKind.StoreOnly)]
    [InlineData("app-only", RoutingActionKind.AppOnly)]
    [InlineData(" block ", RoutingActionKind.Block)]
    public void Then_reads_every_action(string value, RoutingActionKind expected)
    {
        Assert.Equal(expected, RuleConditionParsers.ParseAction(value));
    }

    [Fact]
    public void Unknown_then_is_a_usage_error()
    {
        AssertUsage("--then must be web, app-or-store, store-only, app-only or block.", () => RuleConditionParsers.ParseAction("redirect"));
    }

    [Theory]
    [InlineData("auto", InterstitialMode.Auto)]
    [InlineData("ALWAYS", InterstitialMode.Always)]
    [InlineData("never", InterstitialMode.Never)]
    public void Interstitial_reads_every_mode(string value, InterstitialMode expected)
    {
        Assert.Equal(expected, RuleConditionParsers.ParseInterstitial(value));
    }

    [Fact]
    public void Unknown_interstitial_is_a_usage_error()
    {
        AssertUsage("--interstitial must be auto, always or never.", () => RuleConditionParsers.ParseInterstitial("sometimes"));
    }

    [Fact]
    public void Condition_values_are_canonical_and_without_repeats()
    {
        Assert.Equal(["ios", "android"], RuleConditionParsers.ParsePlatforms(["iOS, android", "ios"]));
        Assert.Equal(["in_app_ig", "browser"], RuleConditionParsers.ParseChannels(["IN_APP_IG", "browser,in_app_ig"]));
        Assert.Equal(["SK", "CZ"], RuleConditionParsers.ParseCountries(["sk,CZ", "Sk"]));
        Assert.Equal(["sk", "pt"], RuleConditionParsers.ParseLanguages(["sk", "pt-BR,SK_sk"]));
        Assert.Equal(["BL", "KI"], RuleConditionParsers.ParseRegions([" bl , KI", "KI"]));
    }

    [Theory]
    [InlineData("iphone")]
    [InlineData("")]
    public void Unknown_platform_uses_the_links_test_wording(string value)
    {
        AssertUsage("--platform must be ios, android, desktop, other or unknown.", () => RuleConditionParsers.ParsePlatforms([value]));
    }

    [Fact]
    public void Unknown_channel_lists_the_channels()
    {
        AssertUsage(
            "--channel must be one of: unknown, browser, crawler, in_app_fb, in_app_ig, in_app_tiktok, in_app_linkedin, "
            + "in_app_snapchat, in_app_x, in_app_whatsapp, in_app_telegram, in_app_pinterest, in_app_other, app.",
            () => RuleConditionParsers.ParseChannels(["instagram"]));
    }

    [Theory]
    [InlineData("CZE", "--country takes two-letter country codes such as SK or SK,CZ. Use CZ.")]
    [InlineData("svk", "--country takes two-letter country codes such as SK or SK,CZ. Use SK.")]
    [InlineData("Slovakia", "--country takes two-letter country codes such as SK or SK,CZ.")]
    [InlineData("S1", "--country takes two-letter country codes such as SK or SK,CZ.")]
    [InlineData(",", "--country takes two-letter country codes such as SK or SK,CZ.")]
    public void Unreadable_country_suggests_the_two_letter_code(string value, string message)
    {
        AssertUsage(message, () => RuleConditionParsers.ParseCountries([value]));
    }

    [Theory]
    [InlineData("english")]
    [InlineData("e")]
    [InlineData("1-SK")]
    public void Unreadable_language_is_a_usage_error(string value)
    {
        AssertUsage("--language takes language codes such as en or sk.", () => RuleConditionParsers.ParseLanguages([value]));
    }

    [Theory]
    [InlineData("", "--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.")]
    [InlineData("  ", "--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.")]
    [InlineData(",", "--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.")]
    [InlineData("Bratislava Region", "--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.")]
    [InlineData("SK-BL", "--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI. Use BL.")]
    [InlineData("sk-ki", "--region takes ISO 3166-2 subdivision codes without the country, such as BL or BL,KI. Use KI.")]
    public void Unreadable_region_is_a_usage_error(string value, string message)
    {
        AssertUsage(message, () => RuleConditionParsers.ParseRegions([value]));
    }

    [Fact]
    public void Generated_id_joins_platform_country_language_and_channel()
    {
        RuleCondition when = new()
        {
            Channel = ["in_app_ig"],
            Language = ["sk"],
            Country = ["SK", "CZ"],
            Platform = ["android"],
            Region = ["BL"],
        };

        Assert.Equal("android-sk-cz-sk-in-app-ig", RuleConditionParsers.GenerateId(when, []));
        Assert.Equal("android-sk-cz", RuleConditionParsers.GenerateId(new RuleCondition { Platform = ["android"], Country = ["SK", "CZ"] }, []));
    }

    [Fact]
    public void Generated_id_falls_back_to_rule_and_avoids_taken_ids()
    {
        RoutingRule[] existing = [RuleSamples.Web("rule", new RuleCondition { Region = ["x"] }), RuleSamples.Web("rule-2", new RuleCondition { Region = ["y"] }), RuleSamples.Default()];

        Assert.Equal("rule-3", RuleConditionParsers.GenerateId(new RuleCondition { Region = ["BL"] }, existing));
        Assert.Equal("default-2", RuleConditionParsers.GenerateId(new RuleCondition { Platform = ["DEFAULT"] }, existing));
        Assert.Equal("ios", RuleConditionParsers.GenerateId(new RuleCondition { Platform = ["ios"] }, existing));
    }

    [Fact]
    public void Generated_id_is_cut_to_forty_characters_without_a_trailing_dash()
    {
        RuleCondition when = new() { Country = ["AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI", "FR", "DE", "GR", "HU"] };

        string id = RuleConditionParsers.GenerateId(when, []);

        Assert.Equal("at-be-bg-hr-cy-cz-dk-ee-fi-fr-de-gr-hu", id);
        Assert.True(id.Length <= RuleConditionParsers.MaxGeneratedIdLength);

        string cut = RuleConditionParsers.GenerateId(when with { Platform = ["ios"] }, []);
        Assert.Equal("ios-at-be-bg-hr-cy-cz-dk-ee-fi-fr-de-gr", cut);

        string cutInWord = RuleConditionParsers.GenerateId(when with { Platform = ["android"] }, []);
        Assert.Equal("android-at-be-bg-hr-cy-cz-dk-ee-fi-fr-de", cutInWord);
        Assert.Equal(RuleConditionParsers.MaxGeneratedIdLength, cutInWord.Length);
    }

    private static void AssertUsage(string message, Action action)
    {
        CliException exception = Assert.Throws<CliException>(action);
        Assert.Equal(ExitCodes.Usage, exception.ExitCode);
        Assert.Equal(message, exception.Message);
    }
}
