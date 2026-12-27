using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class DecisionTextTests
{
    private const string StoreUrl = "https://apps.apple.com/app/id123456789";

    [Theory]
    [InlineData("store_ios", "redirect (302) to the App Store")]
    [InlineData("store_android", "redirect (302) to Google Play")]
    [InlineData("app_open", "open the app: a 302 to the deep link when it is a web link, otherwise the interstitial page")]
    [InlineData("blocked", "blocked: the edge answers 410 Gone")]
    [InlineData("not_found", "not found (404): the rule that matched has no URL to send the client to")]
    [InlineData("preview", "preview")]
    public void Each_decision_has_its_words(string decision, string expected)
    {
        Assert.Equal(expected, DecisionText.Describe(Result(decision), Action(RoutingActionKind.AppOrStore)));
    }

    [Fact]
    public void Without_a_rule_the_words_name_only_the_answer()
    {
        Assert.Equal("not found (404)", DecisionText.Describe(Result("not_found") with { MatchedRuleId = null }, null));
    }

    [Fact]
    public void A_web_decision_redirects_to_the_web_url_and_shows_it()
    {
        SimulateResponse result = Result("web");

        Assert.Equal("redirect (302) to the web URL", DecisionText.Describe(result, Action(RoutingActionKind.Web)));
        Assert.True(DecisionText.ShowsWebUrl(result, Action(RoutingActionKind.Web)));
    }

    [Fact]
    public void A_store_decision_on_desktop_redirects_to_the_store_page_and_hides_the_web_url()
    {
        SimulateResponse result = Result("web", StoreUrl);

        Assert.Equal("redirect (302) to the store page " + StoreUrl, DecisionText.Describe(result, Action(RoutingActionKind.StoreOnly)));
        Assert.False(DecisionText.ShowsWebUrl(result, Action(RoutingActionKind.StoreOnly)));
    }

    [Fact]
    public void An_interstitial_falls_back_to_the_store_unless_the_rule_is_app_only()
    {
        SimulateResponse result = Result("interstitial", StoreUrl);

        Assert.Equal(
            "interstitial page (200): open the app, otherwise the store",
            DecisionText.Describe(result, Action(RoutingActionKind.AppOrStore)));
        Assert.Equal(
            "interstitial page (200): open the app, otherwise the web URL",
            DecisionText.Describe(result, Action(RoutingActionKind.AppOnly)));
        Assert.False(DecisionText.ShowsWebUrl(result, Action(RoutingActionKind.AppOrStore)));
        Assert.True(DecisionText.ShowsWebUrl(result, Action(RoutingActionKind.AppOnly)));
    }

    [Theory]
    [InlineData("app_open", RoutingActionKind.AppOnly, true)]
    [InlineData("app_open", RoutingActionKind.AppOrStore, false)]
    [InlineData("store_ios", RoutingActionKind.AppOnly, false)]
    [InlineData("blocked", RoutingActionKind.Block, false)]
    [InlineData("not_found", RoutingActionKind.Web, false)]
    public void The_web_url_shows_only_where_the_client_goes_there(string decision, RoutingActionKind action, bool shown)
    {
        Assert.Equal(shown, DecisionText.ShowsWebUrl(Result(decision), Action(action)));
    }

    [Fact]
    public void An_unknown_rule_counts_as_no_app_only_rule()
    {
        Assert.False(DecisionText.ShowsWebUrl(Result("app_open"), null));
        Assert.Equal("interstitial page (200): open the app, otherwise the store", DecisionText.Describe(Result("interstitial"), null));
    }

    private static SimulateResponse Result(string decision, string? storeUrl = null) =>
        new()
        {
            MatchedRuleId = "rule",
            Decision = decision,
            Url = "https://shop.example.com/autumn",
            StoreUrl = storeUrl,
            AbBucket = 82,
            ConsentMode = "off",
            Trace = [],
        };

    private static RuleAction Action(RoutingActionKind kind) => new() { Action = kind };
}
