using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RuleTestHintTests
{
    [Theory]
    [InlineData("ios", null, "iphone-safari")]
    [InlineData("android", null, "android-chrome")]
    [InlineData("desktop", null, "desktop")]
    [InlineData("other", null, "desktop")]
    [InlineData(null, null, "desktop")]
    [InlineData("ios", "in_app_ig", "iphone-instagram")]
    [InlineData("ios", "in_app_fb", "iphone-facebook")]
    [InlineData("ios", "in_app_tiktok", "iphone-tiktok")]
    [InlineData("android", "in_app_ig", "android-instagram")]
    [InlineData("android", "in_app_fb", "android-facebook")]
    [InlineData("android", "in_app_tiktok", "android-tiktok")]
    [InlineData(null, "in_app_ig", "iphone-instagram")]
    [InlineData("Android", "IN_APP_FB", "android-facebook")]
    [InlineData("desktop", "in_app_ig", "desktop")]
    [InlineData("ios", "in_app_linkedin", "iphone-safari")]
    public void Preset_follows_the_first_platform_and_in_app_channel(string? platform, string? channel, string preset)
    {
        RuleCondition when = new()
        {
            Platform = platform is null ? null : [platform, "android"],
            Channel = channel is null ? null : [channel],
            Region = [],
        };

        Assert.Equal(
            "kyberware links test autumn --preset " + preset,
            RuleTestHint.For(RuleSamples.Web("rule", when), "autumn"));
    }

    [Fact]
    public void Country_language_and_region_add_their_first_value()
    {
        RuleCondition when = new()
        {
            Platform = ["android"],
            Country = [" ", "SK", "CZ"],
            Language = ["sk", "cs"],
            Region = ["Bratislava Region", "Trnava"],
        };

        Assert.Equal(
            "kyberware links test go.example.com/autumn --preset android-chrome --country SK --language sk --region \"Bratislava Region\"",
            RuleTestHint.For(RuleSamples.Web("android-sk", when), "go.example.com/autumn"));
        Assert.Equal(
            "kyberware links test autumn --preset desktop --region Trnava",
            RuleTestHint.For(RuleSamples.Web("trnava", new RuleCondition { Region = ["Trnava"] }), "autumn"));
    }

    [Fact]
    public void Default_rule_or_no_rule_tests_a_desktop_browser()
    {
        Assert.Equal("kyberware links test autumn --preset desktop", RuleTestHint.For(RuleSamples.Default(), "autumn"));
        Assert.Equal("kyberware links test autumn --preset desktop", RuleTestHint.For(null, "autumn"));
    }
}
