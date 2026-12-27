using Kyberware.Control.Features.Campaigns;
using Kyberware.Domain.Routing;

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
        // 1.0.0-a3 stored it when a request had null for utm. A flat map has only texts.
        CampaignDocument read = CampaignStore.Parse(stored);

        Assert.Empty(read.Utm);
        Assert.Equal("https://example.com/", read.TargetUrl);
        Assert.Equal(["a"], read.Tags);
    }

    [Theory]
    [InlineData("""{"id": "broken"}""")]
    [InlineData("""{"then": {"action": "block"}}""")]
    [InlineData("""{"id": "broken", "then": {"action": "teleport"}}""")]
    [InlineData("""{"id": "broken", "when": {"platform": "ios"}, "then": {"action": "block"}}""")]
    [InlineData("7")]
    [InlineData("null")]
    public void ARuleThatCannotBeRead_DoesNotHideTheOtherValues(string rule)
    {
        // 1.0.0-a3 stored a rule also without its identifier or its action.
        CampaignDocument read = CampaignStore.Parse(
            $$"""{"utm": {"utm_source": "mail"}, "routing_rules": [{{rule}}, {{Rule}}], "target_url": "https://example.com/", "tags": ["a"]}""");

        Assert.Equal("mail", read.Utm["utm_source"]);
        Assert.Equal("https://example.com/", read.TargetUrl);
        Assert.Equal(["a"], read.Tags);
        Assert.Equal("default", Assert.Single(read.RoutingRules).Id);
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
