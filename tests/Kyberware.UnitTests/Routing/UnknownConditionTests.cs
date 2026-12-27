using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Domain.Clients;
using Kyberware.Domain.Links;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Links;

using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Kyberware.UnitTests.Routing;

/// <summary>
/// A later release can add a condition. During a rolling upgrade, and after a way back, this release then serves a rule that it
/// understands only in part. Nobody may get a target that is meant for others, and nobody who must be blocked may get through.
/// </summary>
public sealed class UnknownConditionTests
{
    private const string Default = """{"id":"default","then":{"action":"Web","url":"https://fallback.example.com/","interstitial":"Auto"}}""";

    private static readonly RoutingEngine Engine = new(new FrozenClock(TestClients.Now));

    public static TheoryData<string> Conditions() =>
    [
        """{"weather":["rain"]}""",
        """{"platform":["ios"],"weather":["rain"]}""",
        """{"weather":{"min":2},"platform":["ios"],"tide":"low"}""",
        """{"ab":[{"variant":"a","percent":100}],"weather":["rain"]}""",
        """{"weather":["rain"],"ab":[{"variant":"a","percent":100}]}""",
        """{"weather":null}""",
    ];

    [Theory]
    [MemberData(nameof(Conditions))]
    public void ARule_DoesNotMatch_WhenItHasAConditionThatThisReleaseDoesNotKnow(string when)
    {
        foreach (RoutingActionKind action in Enum.GetValues<RoutingActionKind>().Where(action => action != RoutingActionKind.Block))
        {
            RoutingDecision decision = Evaluate(Read(Rules(when, action)), Platform.Ios);

            Assert.Equal("default", decision.MatchedRuleId);
            Assert.Equal("https://fallback.example.com/", decision.WebUrl);
            Assert.Null(decision.AbVariant);
        }
    }

    [Theory]
    [MemberData(nameof(Conditions))]
    public void ARuleThatBlocks_Applies_AsSoonAsItsOtherConditionsHold(string when)
    {
        RoutingRule[] rules = Read(Rules(when, RoutingActionKind.Block));

        Assert.Equal(DecisionKind.Blocked, Evaluate(rules, Platform.Ios).Kind);

        // A condition that this release knows still limits the rule.
        Assert.Equal(
            when.Contains("platform", StringComparison.Ordinal) ? DecisionKind.Web : DecisionKind.Blocked,
            Evaluate(rules, Platform.Android).Kind);
    }

    /// <summary>
    /// The edge nodes of both releases read the same second cache level. If a node of this release left the condition out there, a
    /// node of the later one would send visitors to a target that is meant for others.
    /// </summary>
    [Theory]
    [MemberData(nameof(Conditions))]
    public void TheCondition_SurvivesBothCacheLevels(string when)
    {
        string stored = Rules(when, RoutingActionKind.Web);
        Assert.True(new SourceGeneratedHybridCacheSerializerFactory().TryCreateSerializer(out IHybridCacheSerializer<LinkSnapshot>? cache));
        ArrayBufferWriter<byte> first = new();
        ArrayBufferWriter<byte> second = new();

        cache.Serialize(SnapshotWith(Read(stored)), first);
        LinkSnapshot read = cache.Deserialize(new ReadOnlySequence<byte>(first.WrittenMemory));
        cache.Serialize(read, second);

        Assert.True(first.WrittenSpan.SequenceEqual(second.WrittenSpan));
        JsonNode rules = JsonNode.Parse(second.WrittenSpan)!["routing_rules"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(stored), rules), rules.ToJsonString());
        Assert.Equal("default", Evaluate(read.RoutingRules, Platform.Ios).MatchedRuleId);
    }

    [Theory]
    [MemberData(nameof(Conditions))]
    public void ACopyOfTheRule_KeepsTheCondition(string when)
    {
        // The control plane copies a rule when the target URL of the short link changes, and so does the CLI client.
        RoutingRule rule = Read(Rules(when, RoutingActionKind.Web))[0];

        RoutingRule copy = rule with { When = rule.When! with { Country = ["SK"] } };

        JsonObject expected = JsonNode.Parse(when)!.AsObject();
        expected["country"] = new JsonArray("SK");
        string written = JsonSerializer.Serialize(copy.When, KyberwareJson.Default);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(written)), written);
    }

    [Fact]
    public void AnUnknownAction_StillGivesNoRules()
    {
        RoutingRule[] rules = Read("""[{"id":"later","when":{"weather":["rain"]},"then":{"action":"Teleport"}},""" + Default + "]");

        Assert.Equal(DecisionKind.NotFound, Evaluate(rules, Platform.Ios).Kind);
    }

    private static string Rules(string when, RoutingActionKind action) =>
        $$$"""[{"id":"later","when":{{{when}}},"then":{"action":"{{{action}}}","url":"https://others.example.com/","store_url":"https://store.example.com/","interstitial":"Auto"}},{{{Default}}}]""";

    /// <summary>Reads the column as an edge node does.</summary>
    private static RoutingRule[] Read(string stored) => DapperLinkStore.DecodeRoutingRules(stored, linkId: 1, NullLogger.Instance);

    private static RoutingDecision Evaluate(IReadOnlyList<RoutingRule> rules, Platform platform) =>
        Engine.Evaluate(rules, TestClients.Client(platform), TestClients.FullConsent, "clk_unknown_condition");

    private static LinkSnapshot SnapshotWith(IReadOnlyList<RoutingRule> rules) => new()
    {
        Id = 1,
        TenantId = Guid.NewGuid(),
        DomainId = Guid.NewGuid(),
        Slug = "later",
        TargetUrl = "https://fallback.example.com/",
        RoutingRules = rules,
        Og = OgMeta.Empty,
        Utm = new Dictionary<string, string>(StringComparer.Ordinal),
        IsActive = true,
        TenantConsentMode = ConsentMode.Off,
    };
}
