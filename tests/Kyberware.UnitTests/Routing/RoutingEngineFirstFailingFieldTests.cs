using System.Text.Json;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Routing;
using Xunit;

namespace Kyberware.UnitTests.Routing;

/// <summary>
/// <see cref="RoutingEngine.FirstFailingField"/> is the engine's own condition check, exposed so the rule
/// simulator explains a decision with the very code that made it. It has to report the field the engine
/// stops on, in the engine's order, and agree with <see cref="RoutingEngine.Evaluate"/> on every outcome.
/// </summary>
public sealed class RoutingEngineFirstFailingFieldTests
{
    private static readonly RoutingEngine Engine = new(new FrozenClock(TestClients.Now));

    /// <summary>Bucket 99: inside a 100 % split, outside a 50 % one.</summary>
    private static readonly string ClickId = TestClients.ClickIdWithBucket(99);

    private static readonly short Bucket = ConsistentBucket.Of(ClickId);

    private static readonly ClientContext Client = TestClients.Client(
        Platform.Ios,
        ClientChannel.InAppInstagram,
        country: "SK",
        region: "BA",
        language: "sk-SK",
        osVersion: "18.0",
        appVersion: "2.0");

    [Fact]
    public void FirstFailingField_EveryFieldHolds_ReturnsNoneAndTheVariant()
    {
        RuleConditionField failed = RoutingEngine.FirstFailingField(
            Scoped(BrokenFrom(null)), Client, TestClients.Now, Bucket, out string? variant);

        Assert.Equal(RuleConditionField.None, failed);
        Assert.Equal("a", variant);
    }

    [Theory]
    [InlineData(RuleConditionField.Platform)]
    [InlineData(RuleConditionField.Country)]
    [InlineData(RuleConditionField.Region)]
    [InlineData(RuleConditionField.Language)]
    [InlineData(RuleConditionField.Channel)]
    [InlineData(RuleConditionField.OsVersion)]
    [InlineData(RuleConditionField.AppVersion)]
    [InlineData(RuleConditionField.TimeWindow)]
    [InlineData(RuleConditionField.Ab)]
    [InlineData(RuleConditionField.Unknown)]
    public void FirstFailingField_ThisFieldAndEveryLaterOneFail_NamesThisField(RuleConditionField first)
    {
        RoutingRule rule = Scoped(BrokenFrom(first));

        RuleConditionField failed = RoutingEngine.FirstFailingField(
            rule, Client, TestClients.Now, Bucket, out string? variant);

        Assert.Equal(first, failed);
        Assert.Null(variant);

        // The engine agrees: the rule loses and the default rule wins.
        RoutingDecision decision = Engine.Evaluate(
            [rule, TestClients.DefaultRule()],
            Client,
            TestClients.FullConsent,
            ClickId);

        Assert.Equal("default", decision.MatchedRuleId);
    }

    [Theory]
    [InlineData(new[] { " SK" }, "sk", RuleConditionField.None)]
    [InlineData(new[] { "sk-SK" }, "sk", RuleConditionField.None)]
    [InlineData(new[] { "sk_SK" }, "sk-sk", RuleConditionField.None)]
    [InlineData(new[] { "sk" }, "sk_sk", RuleConditionField.None)]
    [InlineData(new[] { "", "  ", " sk " }, "sk", RuleConditionField.None)]
    [InlineData(new[] { "-sk" }, "-sk", RuleConditionField.Language)]
    [InlineData(new[] { "", " " }, "sk", RuleConditionField.Language)]
    [InlineData(new[] { "sk" }, null, RuleConditionField.Language)]
    public void FirstFailingField_Language_TrimsSkipsBlanksAndCutsBothSides(
        string[] ruleValues,
        string? clientLanguage,
        RuleConditionField expected)
    {
        RuleConditionField failed = RoutingEngine.FirstFailingField(
            Scoped(new RuleCondition { Language = ruleValues }),
            TestClients.Client(language: clientLanguage),
            TestClients.Now,
            Bucket,
            out _);

        Assert.Equal(expected, failed);
    }

    [Fact]
    public void FirstFailingField_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(
            () => RoutingEngine.FirstFailingField(null!, Client, TestClients.Now, Bucket, out _));
        Assert.Throws<ArgumentNullException>(
            () => RoutingEngine.FirstFailingField(TestClients.DefaultRule(), null!, TestClients.Now, Bucket, out _));
    }

    [Fact]
    public void FirstFailingField_TheDefaultRule_HasNone() =>
        Assert.Equal(
            RuleConditionField.None,
            RoutingEngine.FirstFailingField(TestClients.DefaultRule(), Client, TestClients.Now, Bucket, out _));

    private static RoutingRule Scoped(RuleCondition when) =>
        TestClients.Rule("scoped", when, TestClients.Web("https://scoped.example.com/"));

    /// <summary>
    /// A condition on every field that <see cref="Client"/> satisfies, except that <paramref name="first"/>
    /// and every field the engine checks after it are set to values the client does not satisfy.
    /// </summary>
    private static RuleCondition BrokenFrom(RuleConditionField? first)
    {
        bool Broken(RuleConditionField field) => first is { } start && field >= start;

        return new RuleCondition
        {
            Platform = Broken(RuleConditionField.Platform) ? ["android"] : ["ios"],
            Country = Broken(RuleConditionField.Country) ? ["CZ"] : ["SK"],
            Region = Broken(RuleConditionField.Region) ? ["KE"] : ["BA"],
            Language = Broken(RuleConditionField.Language) ? ["de"] : ["sk"],
            Channel = Broken(RuleConditionField.Channel) ? [ChannelNames.Browser] : [ChannelNames.InAppInstagram],
            OsVersion = Broken(RuleConditionField.OsVersion)
                ? new VersionPredicate { Gte = "19" }
                : new VersionPredicate { Gte = "18" },
            AppVersion = Broken(RuleConditionField.AppVersion)
                ? new VersionPredicate { Lt = "1.0" }
                : new VersionPredicate { Lt = "3.0" },
            TimeWindow = Broken(RuleConditionField.TimeWindow)
                ? new TimeWindowPredicate { From = TestClients.Now.AddDays(1) }
                : new TimeWindowPredicate { From = TestClients.Now.AddDays(-1) },
            Ab = Broken(RuleConditionField.Ab)
                ? [new AbVariant { Variant = "a", Percent = 50 }]
                : [new AbVariant { Variant = "a", Percent = 100 }],
            Unknown = Broken(RuleConditionField.Unknown)
                ? new(StringComparer.Ordinal) { ["weather"] = JsonElement.Parse("[\"rain\"]") }
                : null,
        };
    }
}
