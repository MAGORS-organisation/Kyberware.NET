using System.Text.Json;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RulesYamlWriteTests
{
    [Fact]
    public void Writes_the_header_as_comments_and_the_rules_with_wire_names()
    {
        RoutingRule[] rules =
        [
            new RoutingRule
            {
                Id = "ios",
                When = new RuleCondition { Platform = ["ios"] },
                Then = new RuleAction
                {
                    Action = RoutingActionKind.AppOrStore,
                    DeeplinkPath = "/campaign/autumn",
                    StoreUrl = RuleSamples.IosStore,
                    Interstitial = InterstitialMode.Always,
                },
            },
            RuleSamples.Default(),
        ];

        string text = RulesYaml.Write(rules, ["Routing rules of go.example.com/autumn (link 7319422148110589953, version 3).", "", "Save and close."]);

        Assert.Equal(
            "# Routing rules of go.example.com/autumn (link 7319422148110589953, version 3).\n"
            + "#\n"
            + "# Save and close.\n"
            + "rules:\n"
            + "  - id: ios\n"
            + "    when:\n"
            + "      platform:\n"
            + "        - ios\n"
            + "    then:\n"
            + "      action: app_or_store\n"
            + "      deeplink_path: /campaign/autumn\n"
            + "      store_url: https://apps.apple.com/app/id123456789\n"
            + "      interstitial: always\n"
            + "  - id: default\n"
            + "    then:\n"
            + "      action: web\n"
            + "      url: https://shop.example.com/autumn\n",
            text);
    }

    [Fact]
    public void Header_line_breaks_and_line_separators_start_new_comment_lines_and_control_characters_are_replaced()
    {
        string text = RulesYaml.Write([RuleSamples.Default()], ["first\nsecond\u001B", "third\x2028fourth"]);

        Assert.StartsWith("# first\n# second\xFFFD\n# third\n# fourth\nrules:\n", text, StringComparison.Ordinal);
        Assert.Single(RuleSamples.ReadValid(text));
    }

    [Fact]
    public void A_condition_that_this_client_does_not_know_is_in_the_text_and_the_user_must_remove_it()
    {
        // Without it in the text, the client would remove it from the link, and nobody would notice.
        RoutingRule[] rules =
            [RuleSamples.Web("rain", JsonSerializer.Deserialize<RuleCondition>("""{"weather":["rain"]}""", KyberwareJson.Default)!), RuleSamples.Default()];

        string text = RulesYaml.Write(rules, []);
        RuleProblem problem = Assert.Single(RulesYaml.Read(text).Problems);

        Assert.Contains("    when:\n      weather:\n        - rain\n", text, StringComparison.Ordinal);
        Assert.Equal("rules[0].when.weather", problem.Path);
        Assert.Equal(4, problem.Line);
    }

    [Fact]
    public void Empty_rule_list_is_written_as_an_empty_list()
    {
        Assert.Equal("rules: []\n", RulesYaml.Write([], []));
    }

    [Fact]
    public void Document_element_leaves_out_the_automatic_interstitial_only()
    {
        RoutingRule[] rules =
        [
            RuleSamples.Web("never", new RuleCondition { Platform = ["android"] }) with
            {
                Then = new RuleAction { Action = RoutingActionKind.AppOnly, Interstitial = InterstitialMode.Never },
            },
            RuleSamples.Default(),
        ];

        JsonElement document = RulesYaml.ToDocumentElement(rules);

        JsonElement list = document.GetProperty("rules");
        Assert.Equal("never", list[0].GetProperty("then").GetProperty("interstitial").GetString());
        Assert.False(list[1].GetProperty("then").TryGetProperty("interstitial", out _));
        Assert.Equal("web", list[1].GetProperty("then").GetProperty("action").GetString());
        Assert.False(list[1].TryGetProperty("when", out _));
    }

    [Fact]
    public void Written_rules_read_back_equal_over_a_corpus_of_awkward_values()
    {
        RoutingRule[] corpus =
        [
            new RoutingRule
            {
                Id = "ios-sk",
                When = new RuleCondition
                {
                    Platform = ["ios"],
                    OsVersion = new VersionPredicate { Gte = "17", Lt = "18.2" },
                    AppVersion = new VersionPredicate { Eq = "1.10" },
                    Country = ["SK", "CZ"],
                    Region =
                    [
                        "Bratislava Region", "Košice: east", "#hash", "a # b", "\"quoted\"", "it's", "NO", "18", "true",
                        "~", "", " padded ", "-dash", "? question", "back\\slash", "tab\there", "line\nbreak",
                    ],
                    Language = ["sk", "cs"],
                    Channel = ["in_app_ig", "browser"],
                    TimeWindow = new TimeWindowPredicate
                    {
                        From = new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.FromHours(1)),
                        To = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero),
                        HoursUtc = [9, 10, 17],
                        DaysOfWeekUtc = [1, 2, 3, 4, 5],
                    },
                    Ab = [new AbVariant { Variant = "B", Percent = 30 }, new AbVariant { Variant = "C: control", Percent = 20 }],
                },
                Then = new RuleAction
                {
                    Action = RoutingActionKind.AppOrStore,
                    StoreUrl = "https://apps.apple.com/app/id1?pt=1&ct=a#frag",
                    DeeplinkPath = "/product/123?ref=yaml&x=1",
                    ReferrerTemplate = "dl_cid={click_id}&utm_source={utm_source}",
                    Interstitial = InterstitialMode.Always,
                },
            },
            new RoutingRule
            {
                Id = "日本語-ü",
                When = new RuleCondition { Language = ["ja"] },
                Then = new RuleAction
                {
                    Action = RoutingActionKind.StoreOnly,
                    StoreUrl = "https://play.google.com/store/apps/details?id=a.b",
                    Interstitial = InterstitialMode.Never,
                },
            },
            new RoutingRule { Id = "block", When = new RuleCondition { Country = ["RU"] }, Then = new RuleAction { Action = RoutingActionKind.Block } },
            new RoutingRule
            {
                Id = "app",
                When = new RuleCondition { Platform = ["android"], Region = [] },
                Then = new RuleAction { Action = RoutingActionKind.AppOnly, DeeplinkPath = "/open" },
            },
            new RoutingRule
            {
                Id = "emoji 🎉",
                When = new RuleCondition(),
                Then = new RuleAction { Action = RoutingActionKind.Web, Url = "https://example.com/a b?c=d: e#f" },
            },
            new RoutingRule { Id = "null", Then = new RuleAction { Action = RoutingActionKind.Web, Url = "" } },
        ];

        string text = RulesYaml.Write(corpus, ["Header"]);
        IReadOnlyList<RoutingRule> read = RuleSamples.ReadValid(text);

        Assert.True(RuleEquality.Same(corpus, read), text);
    }

    [Fact]
    public void Written_example_reads_back_equal()
    {
        RoutingRule[] rules = RuleSamples.Autumn();

        Assert.True(RuleEquality.Same(rules, RuleSamples.ReadValid(RulesYaml.Write(rules, ["Routing rules"]))));
    }
}
