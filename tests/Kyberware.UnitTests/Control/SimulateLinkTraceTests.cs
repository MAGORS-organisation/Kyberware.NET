using System.Text.Json;
using Kyberware.Control.Features.Links;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;
using Kyberware.UnitTests.Routing;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The rule simulator's trace explains a decision with the routing engine's own condition check, so it can
/// never contradict <c>matched_rule_id</c>. The simulator once had its own matcher, which did not trim the
/// rule's values, did not cut the rule's language at a subtag and cut the client's only at <c>-</c>; for
/// values such as <c>" SK"</c>, <c>sk-SK</c> or <c>sk_SK</c> its trace said one rule matched while the
/// engine picked another. Each case below runs the simulator's own steps (instant, client, engine,
/// trace) and compares the trace with the decision.
/// </summary>
public sealed class SimulateLinkTraceTests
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
            [Broken(), Fallback()],
            new SimulateRequest(),
            "fallback"),
        new(
            "rule-without-an-action-after-the-one-that-matched",
            [Rule("catch-all", new RuleCondition()), Broken(), Fallback()],
            new SimulateRequest(),
            "catch-all"),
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
        new(
            "condition-of-a-later-release",
            [Later("""{"platform":["ios"],"weather":["rain"]}""", RoutingActionKind.Web), Fallback()],
            new SimulateRequest { Platform = "ios" },
            "fallback"),
        new(
            "condition-of-a-later-release-in-a-rule-that-blocks",
            [Later("""{"platform":["ios"],"weather":["rain"]}""", RoutingActionKind.Block), Fallback()],
            new SimulateRequest { Platform = "ios" },
            "later"),
        new(
            "condition-of-a-later-release-in-a-rule-that-blocks-others",
            [Later("""{"platform":["ios"],"weather":["rain"]}""", RoutingActionKind.Block), Fallback()],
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
        Assert.Equal(
            expectMatch
                ? [("matched", "conditions_met"), ("not_evaluated", "earlier_rule_matched")]
                : [("not_matched", field), ("matched", "default_rule")],
            simulation.Trace.Select(step => (step.Result, step.Reason)));
        Assert.Equal([!expectMatch, false], simulation.Trace.Select(step => step.Detail is not null));
    }

    /// <summary>A program decides by the reason. The detail is for a person, so it names the client and the rule.</summary>
    [Fact]
    public void Trace_ARuleThatLost_NamesTheMemberOfItsCondition_AndSaysWhy()
    {
        VersionPredicate atLeast17 = new() { Gte = "17" };
        (RuleCondition When, SimulateRequest Client, string Reason, string Detail)[] cases =
        [
            (new() { Platform = ["ios"] }, new() { Platform = "android" },
                "platform", "The client is android and the rule requires ios."),
            (new() { Country = [" SK", "CZ"] }, new() { Country = "de" },
                "country", "The country of the client is DE and the rule requires SK, CZ."),
            (new() { Country = ["SK"] }, new(),
                "country", "The country of the client is unknown and the rule requires SK."),
            (new() { Region = ["", "  "] }, new() { Region = "BA" },
                "region", "The region of the client is BA and the rule requires \"\"."),
            (new() { Language = ["", " de ", "cs"] }, new() { Language = "sk-SK" },
                "language", "The language of the client is sk-sk and the rule requires de, cs."),
            (new() { Channel = ["in_app_ig"] }, new() { Channel = "browser" },
                "channel", "The channel of the client is browser and the rule requires in_app_ig."),
            (new() { OsVersion = atLeast17 }, new() { OsVersion = "16.4.1" },
                "os_version", "The operating system version of the client is 16.4.1. The rule requires a different one."),
            (new() { AppVersion = atLeast17 }, new(),
                "app_version", "The app version of the client is unknown. The rule requires a different one."),
            (new() { TimeWindow = new() { From = TestClients.Now.AddDays(1) } }, new(),
                "time_window", "The time 2026-03-14T12:30:00.0000000+00:00 is outside the time window of the rule."),
            (new() { Ab = [new() { Variant = "a", Percent = 30 }] }, new(),
                "ab", "The A/B bucket 80 is outside the share of the rule."),

            // The engine stops at the first member that fails.
            (new() { Country = ["CZ"], Platform = ["android"] }, new() { Platform = "ios", Country = "SK" },
                "platform", "The client is ios and the rule requires android."),
        ];

        foreach ((RuleCondition when, SimulateRequest client, string reason, string detail) in cases)
        {
            Simulation simulation = Simulate([Rule("scoped", when), Fallback()], client, TestClients.ClickIdWithBucket(80));

            Assert.Equal(
                new SimulationStep { RuleNumber = 1, RuleId = "scoped", Result = "not_matched", Reason = reason, Detail = detail },
                simulation.Trace[0]);
        }
    }

    /// <summary>The value of the client is in the sentence of each rule that it fails, and a link can have 50 rules.</summary>
    [Fact]
    public void Trace_ALongValueOfTheClient_IsCutInTheSentence()
    {
        string value = new('X', 1_000);
        RoutingRule[] rules =
        [
            Rule("country", new RuleCondition { Country = ["SK"] }),
            Rule("region", new RuleCondition { Region = ["BA"] }),
            Rule("language", new RuleCondition { Language = ["sk"] }),
            Fallback(),
        ];

        Simulation simulation = Simulate(rules, new SimulateRequest { Country = value, Region = value, Language = value });

        Assert.Equal(
            [
                $"The country of the client is {value[..64]} and the rule requires SK.",
                $"The region of the client is {value[..64]} and the rule requires BA.",
                $"The language of the client is {value[..64].ToLowerInvariant()} and the rule requires sk.",
                null,
            ],
            simulation.Trace.Select(step => step.Detail));
    }

    /// <summary>The edge node of this release does not apply such a rule, or it blocks without the condition. A person must see why.</summary>
    [Theory]
    [InlineData("ios", RoutingActionKind.Web, "not_matched", "weather",
        "The rule does not match, because this release does not know these conditions: weather, tide.")]
    [InlineData("android", RoutingActionKind.Web, "not_matched", "platform",
        "The client is android and the rule requires ios.")]
    [InlineData("ios", RoutingActionKind.Block, "matched", "conditions_met",
        "The rule blocks, although this release does not know these conditions: weather, tide.")]
    [InlineData("android", RoutingActionKind.Block, "not_matched", "platform",
        "The client is android and the rule requires ios.")]
    public void Trace_AConditionOfALaterRelease_IsNamed(
        string platform, RoutingActionKind action, string result, string reason, string detail)
    {
        Simulation simulation = Simulate(
            [Later("""{"weather":["rain"],"platform":["ios"],"tide":2}""", action), Fallback()], new SimulateRequest { Platform = platform });

        Assert.Equal(
            new SimulationStep { RuleNumber = 1, RuleId = "later", Result = result, Reason = reason, Detail = detail },
            simulation.Trace[0]);
    }

    [Fact]
    public void EachMemberOfACondition_IsAReason()
    {
        // The engine names its fields in an enumeration of its own. A client looks for the reason in the rule. The unknown conditions
        // are not a member: each of them has a name of its own.
        IEnumerable<string> members = typeof(RuleCondition).GetProperties()
            .Where(property => property.Name != nameof(RuleCondition.Unknown))
            .Select(property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
        IEnumerable<string> reasons = Enum.GetValues<RuleConditionField>()
            .Where(field => field is not (RuleConditionField.None or RuleConditionField.Unknown))
            .Select(SimulationReasons.From);

        Assert.Equal(members.Order(StringComparer.Ordinal), reasons.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Trace_RulesWithoutAnAction_AreNamed()
    {
        // Only somebody who writes into the database can make such a rule.
        Simulation simulation = Simulate([Broken(), null!, Fallback(), Broken()], new SimulateRequest());

        Assert.Equal(
            [
                new SimulationStep { RuleNumber = 1, RuleId = "broken", Result = "not_matched", Reason = "no_action" },
                new SimulationStep { RuleNumber = 2, RuleId = "", Result = "not_matched", Reason = "no_action" },
                new SimulationStep { RuleNumber = 3, RuleId = "fallback", Result = "matched", Reason = "default_rule" },
                new SimulationStep { RuleNumber = 4, RuleId = "broken", Result = "not_evaluated", Reason = "earlier_rule_matched" },
            ],
            simulation.Trace);
    }

    [Fact]
    public void Trace_AbSplit_HasNoStepOfItsOwn()
    {
        // ab_bucket and ab_variant of the answer say it.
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

        return new Simulation(decision, SimulateLink.BuildTrace(rules, client, at, clickId, SimulationVocabulary.English));
    }

    /// <summary>
    /// The trace has one step for each rule, in their order. The step that matched is the rule of <c>matched_rule_id</c>, and
    /// only the steps after it were not evaluated.
    /// </summary>
    private static void AssertTraceAgreesWithDecision(RoutingRule[] rules, Simulation simulation)
    {
        int decided = PositionOf(rules, simulation.Decision.MatchedRuleId);

        Assert.Equal(
            rules.Select((rule, index) => (index + 1, rule.Id)),
            simulation.Trace.Select(step => (step.RuleNumber, step.RuleId)));
        Assert.Equal(
            decided == 0 ? [] : [decided],
            simulation.Trace.Where(step => step.Result == SimulationResults.Matched).Select(step => step.RuleNumber));
        Assert.Equal(
            decided == 0 ? [] : Enumerable.Range(decided + 1, rules.Length - decided),
            simulation.Trace.Where(step => step.Result == SimulationResults.NotEvaluated).Select(step => step.RuleNumber));
    }

    /// <summary>
    /// The 1-based position of the rule the engine chose, 0 when it chose none, -1 when the identifier is not
    /// in the rule set (which no trace row can agree with).
    /// </summary>
    private static int PositionOf(RoutingRule[] rules, string ruleId)
    {
        if (ruleId.Length == 0)
        {
            return 0;
        }

        int index = Array.FindIndex(rules, rule => string.Equals(rule.Id, ruleId, StringComparison.Ordinal));

        return index < 0 ? -1 : index + 1;
    }

    private static RoutingRule Rule(string id, RuleCondition when) =>
        TestClients.Rule(id, when, TestClients.Web("https://rules.example.com/" + id));

    /// <summary>A rule with a condition as a later release can store it.</summary>
    private static RoutingRule Later(string when, RoutingActionKind action) => TestClients.Rule(
        "later",
        JsonSerializer.Deserialize<RuleCondition>(when, KyberwareJson.Default),
        new RuleAction { Action = action, Url = "https://others.example.com/" });

    private static RoutingRule Fallback() => TestClients.DefaultRule("fallback");

    private static RoutingRule Broken() => new() { Id = "broken", When = null, Then = null! };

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

    /// <summary>One rule set and client, with the rule the engine must choose (empty for none).</summary>
    private sealed record Scenario(
        string Name,
        RoutingRule[] Rules,
        SimulateRequest Request,
        string ExpectedRuleId,
        string ClickId = DefaultClickId);

    /// <summary>What the simulator answered: the engine's decision and the trace.</summary>
    private sealed record Simulation(RoutingDecision Decision, IReadOnlyList<SimulationStep> Trace);
}
