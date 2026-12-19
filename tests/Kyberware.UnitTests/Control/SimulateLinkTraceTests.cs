using System.Globalization;
using System.Text.RegularExpressions;
using Kyberware.Control.Features.Links;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;
using Kyberware.UnitTests.Routing;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The rule simulator's trace explains a decision with the routing engine's own condition check, so it can
/// never contradict <c>matched_rule_id</c>. The simulator once had its own matcher, which did not trim the
/// rule's values, did not cut the rule's language at a subtag and cut the client's only at <c>-</c>; for
/// values such as <c>" SK"</c>, <c>sk-SK</c> or <c>sk_SK</c> its trace said one rule matched while the
/// engine picked another. Each case below runs the simulator's own steps (instant, client, engine,
/// trace) and reads the trace with the patterns the CLI parses it with.
/// </summary>
public sealed partial class SimulateLinkTraceTests
{
    /// <summary>The click identifier the simulator uses when the caller supplies none.</summary>
    private const string DefaultClickId = "simulation";

    private static readonly Scenario[] Scenarios =
    [
        new(
            "first-match-language-with-underscore-subtag",
            [
                Rule("android", new RuleCondition { Platform = ["android"] }),
                Rule("slovak", new RuleCondition { Language = ["sk_SK"] }),
                Rule("slovakia", new RuleCondition { Country = ["SK"] }),
                Fallback(),
            ],
            new SimulateRequest { Platform = "ios", Language = "sk", Country = "SK" },
            "slovak"),
        new(
            "padded-country-and-language",
            [
                Rule("czech", new RuleCondition { Country = [" CZ "], Language = ["cs"] }),
                Rule("slovak", new RuleCondition { Country = ["SK "], Language = [" sk"] }),
                Fallback(),
            ],
            new SimulateRequest { Country = "SK", Language = "sk-SK" },
            "slovak"),
        new(
            "client-language-with-underscore",
            [Rule("slovak", new RuleCondition { Language = ["sk"] }), Fallback()],
            new SimulateRequest { Language = "sk_SK" },
            "slovak"),
        new(
            "client-language-starting-with-a-separator",
            [Rule("odd", new RuleCondition { Language = ["-sk"] }), Fallback()],
            new SimulateRequest { Language = "-sk" },
            "fallback"),
        new(
            "blank-and-padded-values",
            [Rule("bratislava", new RuleCondition { Platform = [" ios"], Region = ["", "  ", " BA "] }), Fallback()],
            new SimulateRequest { Platform = "ios", Region = "BA" },
            "bratislava"),
        new(
            "region-is-not-cut",
            [Rule("banska-bystrica", new RuleCondition { Region = ["SK_BB"] }), Fallback()],
            new SimulateRequest { Region = "SK-BB" },
            "fallback"),
        new(
            "padded-channel-with-os-version",
            [
                Rule(
                    "instagram",
                    new RuleCondition { Channel = ["in_app_ig "], OsVersion = new VersionPredicate { Gte = "17" } }),
                Fallback(),
            ],
            new SimulateRequest { Platform = "ios", Channel = "in_app_ig", OsVersion = "18.0" },
            "instagram"),
        new(
            "unknown-os-version",
            [
                Rule(
                    "new-ios",
                    new RuleCondition { Platform = ["ios"], OsVersion = new VersionPredicate { Gte = "17" } }),
                Fallback(),
            ],
            new SimulateRequest { Platform = "ios" },
            "fallback"),
        new(
            "app-version",
            [Rule("old-app", new RuleCondition { AppVersion = new VersionPredicate { Lt = "2.0" } }), Fallback()],
            new SimulateRequest { AppVersion = "1.5" },
            "old-app"),
        new(
            "time-window-not-yet-open",
            [Rule("launch", new RuleCondition { TimeWindow = new TimeWindowPredicate { From = TestClients.Now.AddDays(1) } }), Fallback()],
            new SimulateRequest(),
            "fallback"),
        new(
            "time-window-at-the-requested-instant",
            [Rule("launch", new RuleCondition { TimeWindow = new TimeWindowPredicate { From = TestClients.Now.AddDays(1) } }), Fallback()],
            new SimulateRequest { At = TestClients.Now.AddDays(2) },
            "launch"),
        new(
            "time-window-with-the-default-instant",
            [Rule("running", new RuleCondition { TimeWindow = new TimeWindowPredicate { From = TestClients.Now.AddYears(-1) } }), Fallback()],
            new SimulateRequest { At = DateTimeOffset.MinValue },
            "running"),
        new(
            "ab-bucket-inside-the-share",
            [Rule("split", new RuleCondition { Ab = [new AbVariant { Variant = "a", Percent = 30 }] }), Fallback()],
            new SimulateRequest(),
            "split",
            TestClients.ClickIdWithBucket(10)),
        new(
            "ab-bucket-outside-the-share",
            [Rule("split", new RuleCondition { Ab = [new AbVariant { Variant = "a", Percent = 30 }] }), Fallback()],
            new SimulateRequest(),
            "fallback",
            TestClients.ClickIdWithBucket(80)),
        new(
            "rule-without-an-action",
            [new RoutingRule { Id = "broken", When = null, Then = null! }, Fallback()],
            new SimulateRequest(),
            "fallback"),
        new(
            "empty-condition",
            [Rule("catch-all", new RuleCondition()), Fallback()],
            new SimulateRequest { Platform = "desktop" },
            "catch-all"),
        new(
            "no-default-rule-and-no-match",
            [Rule("german", new RuleCondition { Language = ["de"] })],
            new SimulateRequest { Language = "sk" },
            ""),
        new(
            "no-rules",
            [],
            new SimulateRequest(),
            ""),
        new(
            "default-rule-only",
            [Fallback()],
            new SimulateRequest { Platform = "android" },
            "fallback"),
    ];

    public static TheoryData<string> ScenarioNames()
    {
        TheoryData<string> names = [];

        foreach (Scenario scenario in Scenarios)
        {
            names.Add(scenario.Name);
        }

        return names;
    }

    [Theory]
    [MemberData(nameof(ScenarioNames))]
    public void Trace_AgreesWithMatchedRuleId(string name)
    {
        Scenario scenario = Scenarios.Single(candidate => candidate.Name == name);

        Simulation simulation = Simulate(scenario.Rules, scenario.Request, scenario.ClickId);

        Assert.Equal(scenario.ExpectedRuleId, simulation.Decision.MatchedRuleId);
        AssertTraceAgreesWithDecision(scenario.Rules, simulation);
    }

    [Theory]
    // Language: trimmed, blank values skipped, primary subtags cut at '-' or '_' on both sides.
    [InlineData("language", new[] { " SK" }, "sk", true)]
    [InlineData("language", new[] { "sk-SK" }, "sk", true)]
    [InlineData("language", new[] { "sk_SK" }, "sk-SK", true)]
    [InlineData("language", new[] { "sk" }, "sk_SK", true)]
    [InlineData("language", new[] { "", "  ", " sk " }, "sk-SK", true)]
    [InlineData("language", new[] { "SK" }, "sk-SK", true)]
    [InlineData("language", new[] { "-sk" }, "-sk", false)]
    [InlineData("language", new[] { "_sk" }, "_sk", false)]
    [InlineData("language", new[] { "de", "cs" }, "sk", false)]
    [InlineData("language", new[] { "", " " }, "sk", false)]
    [InlineData("language", new[] { "sk" }, null, false)]
    // Country: trimmed, compared ignoring case.
    [InlineData("country", new[] { " SK " }, "sk", true)]
    [InlineData("country", new[] { "", "SK" }, "SK", true)]
    [InlineData("country", new[] { "CZ" }, "SK", false)]
    [InlineData("country", new[] { "SK" }, null, false)]
    // Region: trimmed, compared ignoring case, nothing cut.
    [InlineData("region", new[] { " BA" }, "BA", true)]
    [InlineData("region", new[] { "ba" }, "BA", true)]
    [InlineData("region", new[] { "SK-BL" }, "SK-BL", true)]
    [InlineData("region", new[] { "SK_BL" }, "SK-BL", false)]
    [InlineData("region", new[] { "BA" }, null, false)]
    // Platform and channel: trimmed canonical names.
    [InlineData("platform", new[] { "IOS " }, "ios", true)]
    [InlineData("platform", new[] { "", "android" }, "android", true)]
    [InlineData("platform", new[] { "android" }, "ios", false)]
    [InlineData("channel", new[] { " in_app_ig" }, "in_app_ig", true)]
    [InlineData("channel", new[] { "browser" }, "in_app_ig", false)]
    public void Trace_OneCondition_SaysWhatTheEngineDecided(
        string field,
        string[] ruleValues,
        string? clientValue,
        bool expectMatch)
    {
        RoutingRule[] rules = [Rule("scoped", ConditionOn(field, ruleValues)), Fallback()];

        Simulation simulation = Simulate(rules, RequestWith(field, clientValue));

        Assert.Equal(expectMatch ? "scoped" : "fallback", simulation.Decision.MatchedRuleId);
        AssertTraceAgreesWithDecision(rules, simulation);
        Assert.Equal(2, simulation.Trace.Count);

        if (expectMatch)
        {
            Assert.Equal("Rule 1 \"scoped\" matched: every condition held.", simulation.Trace[0]);
            Assert.Equal(
                "Rule 2 \"fallback\" was not evaluated because rule 1 had already matched.",
                simulation.Trace[1]);
        }
        else
        {
            Assert.StartsWith("Rule 1 \"scoped\" did not match: ", simulation.Trace[0], StringComparison.Ordinal);
            Assert.Equal("Rule 2 \"fallback\" is the default rule, so it matches every client.", simulation.Trace[1]);
        }
    }

    [Fact]
    public void Trace_LanguageMismatch_ListsTheRuleValuesAsTheEngineReadsThem()
    {
        Simulation simulation = Simulate(
            [Rule("scoped", new RuleCondition { Language = ["", " de ", "cs"] }), Fallback()],
            new SimulateRequest { Language = "sk-SK" });

        Assert.Equal(
            "Rule 1 \"scoped\" did not match: the client language is sk-sk and the rule requires de, cs.",
            simulation.Trace[0]);
    }

    [Fact]
    public void Trace_OnlyBlankValues_SaysTheRuleRequiresAnEmptyValue()
    {
        Simulation simulation = Simulate(
            [Rule("scoped", new RuleCondition { Region = ["", "  "] }), Fallback()],
            new SimulateRequest { Region = "BA" });

        Assert.Equal(
            "Rule 1 \"scoped\" did not match: the client region is BA and the rule requires \"\".",
            simulation.Trace[0]);
    }

    [Fact]
    public void Trace_ClientWithoutTheValue_SaysUnknown()
    {
        Simulation simulation = Simulate(
            [Rule("scoped", new RuleCondition { Country = [" SK"] }), Fallback()],
            new SimulateRequest());

        Assert.Equal(
            "Rule 1 \"scoped\" did not match: the client is in unknown and the rule requires SK.",
            simulation.Trace[0]);
    }

    [Fact]
    public void Trace_SeveralFieldsFail_ReportsTheFirstOneTheEngineChecks()
    {
        Simulation simulation = Simulate(
            [Rule("scoped", new RuleCondition { Country = ["CZ"], Platform = ["android"] }), Fallback()],
            new SimulateRequest { Platform = "ios", Country = "SK" });

        Assert.Equal(
            "Rule 1 \"scoped\" did not match: the client is ios and the rule requires android.",
            simulation.Trace[0]);
    }

    [Fact]
    public void Trace_AbSplit_NamesTheVariantTheEngineSelected()
    {
        RoutingRule[] rules =
        [
            Rule(
                "split",
                new RuleCondition
                {
                    Ab = [new AbVariant { Variant = "a", Percent = 50 }, new AbVariant { Variant = "b", Percent = 50 }],
                }),
            Fallback(),
        ];

        Simulation simulation = Simulate(rules, new SimulateRequest(), TestClients.ClickIdWithBucket(70));

        Assert.Equal("b", simulation.Decision.AbVariant);
        Assert.Equal(
            [
                "Rule 1 \"split\" matched: every condition held.",
                "A/B variant \"b\" was selected for bucket 70.",
                "Rule 2 \"fallback\" was not evaluated because rule 1 had already matched.",
            ],
            simulation.Trace);
        AssertTraceAgreesWithDecision(rules, simulation);
    }

    [Fact]
    public void EvaluationInstant_NoInstantOrTheDefaultOne_IsNow()
    {
        FrozenClock clock = new(TestClients.Now);

        Assert.Equal(TestClients.Now, SimulateLink.EvaluationInstant(null, clock));
        Assert.Equal(TestClients.Now, SimulateLink.EvaluationInstant(default(DateTimeOffset), clock));
    }

    [Fact]
    public void EvaluationInstant_RequestedInstant_IsKept()
    {
        DateTimeOffset requested = new(2026, 12, 24, 18, 0, 0, TimeSpan.FromHours(1));

        Assert.Equal(requested, SimulateLink.EvaluationInstant(requested, new FrozenClock(TestClients.Now)));
    }

    /// <summary>Runs the simulator's own steps, without storage: instant, client, engine, trace.</summary>
    private static Simulation Simulate(
        IReadOnlyList<RoutingRule> rules,
        SimulateRequest request,
        string clickId = DefaultClickId)
    {
        FrozenClock clock = new(TestClients.Now);
        DateTimeOffset at = SimulateLink.EvaluationInstant(request.At, clock);
        ClientContext client = SimulateLink.BuildClient(request, classifier: null, at);
        RoutingDecision decision = new RoutingEngine(clock).Evaluate(rules, client, TestClients.FullConsent, clickId);
        List<string> trace = SimulateLink.BuildTrace(rules, client, at, clickId, decision, SimulationVocabulary.English);

        return new Simulation(decision, trace);
    }

    /// <summary>
    /// Reads the trace as the CLI does: the rule number on the one "matched" or "default rule" line must be
    /// the position of <c>matched_rule_id</c> (no such line when it is empty), and the A/B line must name
    /// the engine's variant.
    /// </summary>
    private static void AssertTraceAgreesWithDecision(IReadOnlyList<RoutingRule> rules, Simulation simulation)
    {
        List<int> matchedRows = [];
        List<string> variants = [];

        foreach (string line in simulation.Trace)
        {
            Match matched = MatchedLine().Match(line);
            Match byDefault = DefaultLine().Match(line);
            Match variant = VariantLine().Match(line);

            if (matched.Success)
            {
                matchedRows.Add(int.Parse(matched.Groups[1].Value, CultureInfo.InvariantCulture));
            }
            else if (byDefault.Success)
            {
                matchedRows.Add(int.Parse(byDefault.Groups[1].Value, CultureInfo.InvariantCulture));
            }
            else if (variant.Success)
            {
                variants.Add(variant.Groups[1].Value);
            }
        }

        int decided = PositionOf(rules, simulation.Decision.MatchedRuleId);

        if (decided == 0)
        {
            Assert.Empty(matchedRows);
        }
        else
        {
            Assert.Equal(decided, Assert.Single(matchedRows));
        }

        if (simulation.Decision.AbVariant is null)
        {
            Assert.Empty(variants);
        }
        else
        {
            Assert.Equal(simulation.Decision.AbVariant, Assert.Single(variants));
        }
    }

    /// <summary>
    /// The 1-based position of the rule the engine chose, 0 when it chose none, -1 when the identifier is not
    /// in the rule set (which no trace row can agree with).
    /// </summary>
    private static int PositionOf(IReadOnlyList<RoutingRule> rules, string ruleId)
    {
        if (ruleId.Length == 0)
        {
            return 0;
        }

        for (int i = 0; i < rules.Count; i++)
        {
            if (string.Equals(rules[i].Id, ruleId, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static RoutingRule Rule(string id, RuleCondition when) =>
        TestClients.Rule(id, when, TestClients.Web("https://rules.example.com/" + id));

    private static RoutingRule Fallback() => TestClients.DefaultRule("fallback");

    private static RuleCondition ConditionOn(string field, string[] values) => field switch
    {
        "platform" => new RuleCondition { Platform = values },
        "country" => new RuleCondition { Country = values },
        "region" => new RuleCondition { Region = values },
        "language" => new RuleCondition { Language = values },
        "channel" => new RuleCondition { Channel = values },
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "No such condition field."),
    };

    private static SimulateRequest RequestWith(string field, string? value) => field switch
    {
        "platform" => new SimulateRequest { Platform = value },
        "country" => new SimulateRequest { Country = value },
        "region" => new SimulateRequest { Region = value },
        "language" => new SimulateRequest { Language = value },
        "channel" => new SimulateRequest { Channel = value },
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "No such condition field."),
    };

    [GeneratedRegex("^Rule (\\d+) \"(.*)\" matched: (.*)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex MatchedLine();

    [GeneratedRegex("^Rule (\\d+) \"(.*)\" is the default rule, so it matches every client\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex DefaultLine();

    [GeneratedRegex("^A/B variant \"(.*)\" was selected for bucket (\\d+)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex VariantLine();

    /// <summary>One rule set and client, with the rule the engine must choose (empty for none).</summary>
    private sealed record Scenario(
        string Name,
        RoutingRule[] Rules,
        SimulateRequest Request,
        string ExpectedRuleId,
        string ClickId = DefaultClickId);

    /// <summary>What the simulator answered: the engine's decision and the trace.</summary>
    private sealed record Simulation(RoutingDecision Decision, IReadOnlyList<string> Trace);
}
