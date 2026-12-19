using System.Text.Json;

using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;
using Kyberware.Persistence.Fast.Links;
using Kyberware.UnitTests.Routing;

using Microsoft.Extensions.Logging;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// How the resolve-path store reads a <c>routing_rules</c> document that does not deserialize.
/// </summary>
/// <remarks>
/// Before, the exception escaped the store, the edge reported the lookup as failed and answered
/// <c>503</c> for that link on every request without caching anything, so one hand-edited row cost
/// one query per click. Now it reads as an empty rule set: the engine answers the ordinary
/// <c>404</c>, the snapshot is cached like any other link that does not serve, and the link id is
/// logged so the row can be found.
/// </remarks>
public sealed class DapperLinkStoreRulesTests
{
    [Fact]
    public void DecodeRoutingRules_AWellFormedDocument_IsReadInAuthorOrder()
    {
        // Written by the same source-generated metadata the control plane stores the column with.
        RoutingRule[] stored =
        [
            new RoutingRule
            {
                Id = "ios",
                When = new RuleCondition { Platform = ["ios"] },
                Then = new RuleAction { Action = RoutingActionKind.AppOrStore, StoreUrl = "https://apps.apple.com/app/id1" },
            },
            new RoutingRule { Id = "default", Then = new RuleAction { Action = RoutingActionKind.Web, Url = "https://example.com" } },
        ];

        CollectingLogger logger = new();

        RoutingRule[] rules = DapperLinkStore.DecodeRoutingRules(
            JsonSerializer.Serialize(stored, KyberwareDomainJsonContext.Default.RoutingRuleArray),
            linkId: 42,
            logger);

        Assert.Equal(["ios", "default"], rules.Select(r => r.Id));
        Assert.Equal(RoutingActionKind.AppOrStore, rules[0].Then.Action);
        Assert.Empty(logger.Entries);
    }

    [Theory]
    [InlineData("""{ "not": "an array" }""")]
    [InlineData("""[ { "id": "r1" } ]""")]
    [InlineData("""[ { "id": "r1", "then": { "action": "teleport" } } ]""")]
    [InlineData("""[ { "id": "r1", "when": { "platform": "ios" }, "then": { "action": "web", "url": "https://example.com" } } ]""")]
    [InlineData("""[ 1, 2, 3 ]""")]
    [InlineData("""[ { "id": "r1", "then": { "action": "web" """)]
    public void DecodeRoutingRules_ADocumentThatDoesNotDeserialize_IsAnEmptyRuleSetAndAWarningNamingTheLink(string json)
    {
        CollectingLogger logger = new();

        RoutingRule[] rules = DapperLinkStore.DecodeRoutingRules(json, linkId: 9_000_123, logger);

        Assert.Empty(rules);

        (LogLevel level, string message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("9000123", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeRoutingRules_JsonNull_IsAnEmptyRuleSetWithoutAWarning()
    {
        CollectingLogger logger = new();

        Assert.Empty(DapperLinkStore.DecodeRoutingRules("null", linkId: 7, logger));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void AnEmptyRuleSet_IsAnsweredNotFoundByTheEngine()
    {
        // The other half of the contract the store relies on: what it hands over in place of an
        // unreadable document is something the engine answers with the deny-by-default decision.
        RoutingEngine engine = new(new FrozenClock(TestClients.Now));

        RoutingDecision decision = engine.Evaluate(
            DapperLinkStore.DecodeRoutingRules("""{ "broken": true }""", linkId: 1, new CollectingLogger()),
            TestClients.Client(),
            TestClients.FullConsent,
            "clk_unreadable");

        Assert.Equal(DecisionKind.NotFound, decision.Kind);
    }

    private sealed class CollectingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
