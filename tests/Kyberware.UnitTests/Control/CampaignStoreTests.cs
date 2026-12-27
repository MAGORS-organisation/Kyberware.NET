using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Control.Features.Campaigns;
using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The stored document of a campaign. An older release can have written it, and it must not hide what it still has.
/// </summary>
public sealed class CampaignStoreTests
{
    private const string Rule = """{"id": "default", "then": {"action": "app_or_store", "store_url": "https://example.com/store"}}""";

    [Fact]
    public void ADocument_IsReadAsItWasWritten()
    {
        CampaignDocument written = CampaignStore.Parse(
            $$"""{"utm": {"utm_source": "mail"}, "routing_rules": [{{Rule}}], "target_url": "https://example.com/", "og": {"title": "Sale"}, "tags": ["a"]}""");

        CampaignDocument read = CampaignStore.Parse(CampaignStore.Render(written));

        Assert.Equal("mail", read.Utm["utm_source"]);
        Assert.Equal(RoutingActionKind.AppOrStore, Assert.Single(read.RoutingRules).Then.Action);
        Assert.Equal("https://example.com/", read.TargetUrl);
        Assert.Equal("Sale", read.Og?.Title);
        Assert.Equal(["a"], read.Tags);
        Assert.Equal(CampaignStore.Render(written), CampaignStore.Render(read));
    }

    [Fact]
    public void AFlatMap_IsTheUtmParameters()
    {
        CampaignDocument read = CampaignStore.Parse("""{"utm_source": "mail", "utm_medium": null}""");

        Assert.Equal("utm_source", Assert.Single(read.Utm).Key);
        Assert.Empty(read.RoutingRules);
    }

    [Theory]
    [InlineData("""{"target_url": "https://example.com/", "routing_rules": [], "tags": ["a"]}""")]
    [InlineData("""{"target_url": "https://example.com/", "tags": ["a"]}""")]
    [InlineData("""{"target_url": "https://example.com/", "tags": ["a"], "utm": null}""")]
    public void ADocumentWithoutUtmParameters_IsNotAFlatMap(string stored)
    {
        // 1.0.0-a3 stored it when a request had null for utm.
        CampaignDocument read = CampaignStore.Parse(stored);

        Assert.Empty(read.Utm);
        Assert.Equal("https://example.com/", read.TargetUrl);
        Assert.Equal(["a"], read.Tags);
    }

    [Theory]
    [InlineData("""{"target_url": "https://example.com/"}""", "https://example.com/", null)]
    [InlineData("""{"deeplink_path": "/winter"}""", null, "/winter")]
    [InlineData("""{"target_url": "https://example.com/", "deeplink_path": "/winter"}""", "https://example.com/", "/winter")]
    public void ADocumentWithOnlyTexts_IsNotAFlatMap(string stored, string? target, string? path)
    {
        // 1.0.0-a3 stored it when a request had null for each list. A client that writes null for each unset member sends this.
        CampaignDocument read = CampaignStore.Parse(stored);

        Assert.Empty(read.Utm);
        Assert.Equal(target, read.TargetUrl);
        Assert.Equal(path, read.DeeplinkPath);
    }

    [Theory]
    [InlineData("""{"id": "broken"}""")]
    [InlineData("""{"then": {"action": "block"}}""")]
    [InlineData("""{"id": "broken", "then": {"action": "teleport"}}""")]
    [InlineData("""{"id": "broken", "when": {"platform": "ios"}, "then": {"action": "block"}}""")]
    [InlineData("""{"id": "broken", "when": {"time_window": {"time_zone": "Europe/Bratislava"}}, "then": {"action": "block"}}""")]
    [InlineData("""{"id": "broken", "then": {"action": "block", "delay_seconds": 5}}""")]
    [InlineData("""{"id": "broken", "when": {"country": [null]}, "then": {"action": "block"}}""")]
    [InlineData("""{"id": "broken", "when": {"platform": ["ios"], "ab": [null, null]}, "then": {"action": "block"}}""")]
    [InlineData("7")]
    [InlineData("null")]
    public void ARuleThatCannotBeRead_DoesNotHideTheOtherValues(string rule)
    {
        // 1.0.0-a3 stored a rule also without its identifier or its action, and with a list that has only null. Without the
        // null, this list would be empty, and an empty list is no condition: the rule would then block each client.
        CampaignDocument read = CampaignStore.Parse(
            $$"""{"utm": {"utm_source": "mail"}, "routing_rules": [{{rule}}, {{Rule}}], "target_url": "https://example.com/", "tags": ["a"]}""");

        Assert.Equal("mail", read.Utm["utm_source"]);
        Assert.Equal("https://example.com/", read.TargetUrl);
        Assert.Equal(["a"], read.Tags);
        Assert.Equal("default", Assert.Single(read.RoutingRules).Id);
    }

    /// <summary>
    /// The answer has a condition that only a later release knows. Without it, a client that sends the rules back would remove it, and
    /// nobody would notice. A new short link cannot get the rule, because this release cannot check it.
    /// </summary>
    [Fact]
    public void AConditionOfALaterRelease_IsInTheRules_ButNoShortLinkGetsThem()
    {
        const string rule = """{"id": "later", "when": {"platform": ["ios"], "weather": ["rain"]}, "then": {"action": "block", "interstitial": "auto"}}""";
        const string stored = $$"""{"routing_rules": [{{rule}}, {{Rule}}]}""";

        string shown = JsonSerializer.Serialize(CampaignStore.Parse(stored).RoutingRules[0], KyberwareJson.Default);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(rule), JsonNode.Parse(shown)), shown);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(rule), JsonNode.Parse(CampaignStore.RulesForExport(stored))![0]));
        Assert.False(CampaignStore.CanCheckRules(stored));
        Assert.True(CampaignStore.CanCheckRules($$"""{"routing_rules": [{{Rule}}]}"""));
        Assert.False(CampaignStore.CanCheckRules("""{"routing_rules": [{"id": "broken"}]}"""));
    }

    [Fact]
    public void NullAndEmptyTexts_AreLeftOut_SoThatTheApiAcceptsTheValues()
    {
        // 1.0.0-a3 stored all of them.
        CampaignDocument read = CampaignStore.Parse(
            $$"""
              {
                "utm": {"utm_source": null, "utm_medium": "email"}, "tags": [null, "a"], "target_url": "", "deeplink_path": " ",
                "routing_rules": [
                  null,
                  {
                    "id": "a",
                    "when": {"platform": ["ios", null], "country": [null, "SK"], "ab": [{"variant": "x", "percent": 5}, null], "os_version": null},
                    "then": {"action": "web", "url": "https://example.com/"}
                  },
                  {{Rule}}
                ]
              }
              """);

        Dictionary<string, string[]> errors = [];
        ControlJson.ValidateNulls(read, errors);
        Assert.Empty(errors);
        Assert.Equal("utm_medium", Assert.Single(read.Utm).Key);
        Assert.Equal(["a"], read.Tags);
        Assert.Null(read.TargetUrl);
        Assert.Null(read.DeeplinkPath);
        Assert.Equal(["a", "default"], read.RoutingRules.Select(rule => rule.Id));
        RuleCondition condition = read.RoutingRules[0].When!;
        Assert.Equal(["ios"], condition.Platform!);
        Assert.Equal(["SK"], condition.Country!);
        Assert.Equal("x", Assert.Single(condition.Ab!).Variant);
    }

    [Theory]
    [InlineData("utm", """{"utm_source": 7}""")]
    [InlineData("tags", "\"a\"")]
    [InlineData("og", "[]")]
    [InlineData("target_url", "7")]
    [InlineData("routing_rules", "{}")]
    public void AMemberThatCannotBeRead_DoesNotHideTheOthers(string member, string value)
    {
        JsonObject stored = JsonNode.Parse(
            $$"""{"utm": {"utm_source": "mail"}, "routing_rules": [{{Rule}}], "target_url": "https://example.com/", "og": {"title": "Sale"}, "tags": ["a"]}""")!
            .AsObject();
        string all = CampaignStore.Render(CampaignStore.Parse(stored.ToJsonString()));
        stored[member] = JsonNode.Parse(value);

        JsonObject read = JsonNode.Parse(CampaignStore.Render(CampaignStore.Parse(stored.ToJsonString())))!.AsObject();

        JsonObject expected = JsonNode.Parse(all)!.AsObject();
        _ = expected.Remove(member);

        // An empty list and an empty map are in a new document too.
        if (JsonNode.Parse(CampaignStore.Render(new CampaignDocument()))![member] is { } empty)
        {
            expected[member] = empty.DeepClone();
        }

        Assert.True(JsonNode.DeepEquals(expected, read), read.ToJsonString());
    }

    [Fact]
    public void AChange_KeepsEachOtherMemberAsItIsStored()
    {
        // The first rule cannot be read, and a later release can add a member. Nobody asked to remove one of them.
        const string stored =
            """
            {
              "utm": {"utm_source": null}, "tags": ["a"], "target_url": "https://example.com/", "color": "red",
              "routing_rules": [{"when": {"platform": ["ios"]}, "then": {"action": "block"}}, {"id": "default", "then": {"action": "teleport"}}]
            }
            """;

        string changed = CampaignStore.Replace(stored, new CampaignDocument { Tags = ["b"], DeeplinkPath = "/b" }, ["tags", "deeplink_path", "target_url"]);

        JsonObject expected = JsonNode.Parse(stored)!.AsObject();
        expected["tags"] = new JsonArray("b");
        expected["deeplink_path"] = "/b";
        _ = expected.Remove("target_url");
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(changed)), changed);
    }

    /// <summary>
    /// A new link gets the rules of the campaign, and the edge node reads only the rules. So the default rule goes where the target of
    /// the campaign goes, as the one of a short link does. All other values of the rule stay as they are stored.
    /// </summary>
    [Theory]
    [InlineData("""{"id": "default", "then": {"action": "web", "url": "https://example.com/old", "delay": 5}}""", true)]
    [InlineData("""{"id": "default", "when": null, "then": {"action": "web", "url": " https://example.com/old "}}""", true)]
    [InlineData("""{"id": "default", "then": {"action": "web", "url": "https://example.com/authored"}}""", false)]
    [InlineData("""{"id": "default", "then": {"action": "app_only", "url": "https://example.com/old"}}""", false)]
    [InlineData("""{"id": "ios", "when": {"platform": ["ios"]}, "then": {"action": "web", "url": "https://example.com/old"}}""", false)]
    [InlineData("""{"id": "default", "then": {"action": "teleport", "url": "https://example.com/old"}}""", false)]
    [InlineData("7", false)]
    public void ANewTarget_MovesTheDefaultRuleThatGoesToTheOldOne(string rule, bool moves)
    {
        string stored = $$"""{"utm": {}, "target_url": " https://example.com/old", "routing_rules": [{{rule}}, null, {{Rule}}]}""";
        CampaignDocument values = new() { TargetUrl = "https://example.com/new" };

        string changed = CampaignStore.Replace(stored, values, ["target_url"]);

        JsonObject expected = JsonNode.Parse(stored)!.AsObject();
        expected["target_url"] = "https://example.com/new";

        if (moves)
        {
            expected["routing_rules"]![0]!["then"]!["url"] = "https://example.com/new";
        }

        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(changed)), changed);
    }

    [Fact]
    public void NoRuleMoves_WhenTheTargetIsCleared_OrWhenTheRequestHasRules()
    {
        const string stored =
            """{"target_url": "https://example.com/old", "routing_rules": [{"id": "default", "then": {"action": "web", "url": "https://example.com/old"}}]}""";
        CampaignDocument withRules = CampaignStore.Parse(stored) with { TargetUrl = "https://example.com/new" };

        foreach (string changed in new[]
        {
            CampaignStore.Replace(stored, new CampaignDocument(), ["target_url"]),
            CampaignStore.Replace(stored, withRules, ["target_url", "routing_rules"]),
        })
        {
            Assert.Equal("https://example.com/old", Assert.Single(CampaignStore.Parse(changed).RoutingRules).Then.Url);
        }
    }

    [Theory]
    [InlineData("""{"target_url": "https://example.com/"}""", """{"target_url": "https://example.com/", "tags": ["b"], "utm": {}}""")]
    [InlineData("""{"utm_source": "mail"}""", """{"utm": {"utm_source": "mail"}, "tags": ["b"]}""")]
    [InlineData("{}", """{"tags": ["b"], "utm": {}}""")]
    [InlineData("[]", """{"tags": ["b"], "utm": {}}""")]
    [InlineData(null, """{"tags": ["b"], "utm": {}}""")]
    public void AfterAChange_TheDocumentHasTheMemberThatAnOlderReleaseLooksFor(string? stored, string expected)
    {
        // 1.0.0-a3 takes a document without "utm" for a flat map of UTM parameters.
        string changed = CampaignStore.Replace(stored, new CampaignDocument { Tags = ["b"] }, ["tags"]);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(changed)), changed);
    }

    [Theory]
    [InlineData("""{"when": {"platform": ["ios"]}, "then": {"action": "block"}}""")]
    [InlineData("""{"id": "later", "when": {"time_window": {"time_zone": "Europe/Bratislava"}}, "then": {"action": "block"}}""")]
    public void TheRulesOfAnExport_AreTheOnesOfTheApi_OrAsTheyAreStored(string broken)
    {
        const string withNull = """{"id": "a", "when": {"platform": ["ios", null]}, "then": {"action": "block"}}""";

        Assert.Equal("[]", CampaignStore.RulesForExport("""{"utm_source": "mail"}"""));
        Assert.Equal(["a", "default"], Ids(CampaignStore.RulesForExport($$"""{"routing_rules": [{{withNull}}, null, {{Rule}}]}""")));
        Assert.DoesNotContain("null", CampaignStore.RulesForExport($$"""{"routing_rules": [{{withNull}}, null, {{Rule}}]}"""), StringComparison.Ordinal);

        // One rule cannot be read, so the owner must see all of them.
        string stored = $"[{withNull}, {broken}, {Rule}]";
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(stored), JsonNode.Parse(CampaignStore.RulesForExport($$"""{"routing_rules": {{stored}}}"""))));

        static IEnumerable<string?> Ids(string rules) => JsonNode.Parse(rules)!.AsArray().Select(rule => (string?)rule?["id"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"utm": {}, "tags": "a"}""")]
    public void ADocumentThatNobodyCanRead_HasNoValues(string? stored)
    {
        CampaignDocument read = CampaignStore.Parse(stored);

        Assert.Empty(read.Utm);
        Assert.Empty(read.RoutingRules);
        Assert.Empty(read.Tags);
        Assert.Null(read.TargetUrl);
    }
}
