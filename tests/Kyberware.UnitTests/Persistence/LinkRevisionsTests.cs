using Kyberware.Domain.Entities;
using Kyberware.Persistence.Internal;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// A stored version of a short link is read by each later release, and also by the release before when an operator goes
/// back to it. So the form of the document must not change.
/// </summary>
public sealed class LinkRevisionsTests
{
    /// <summary>What <c>1.0.0-a1</c> to <c>1.0.0-a3</c> store. The identifier is too large for a number of JavaScript.</summary>
    private const string Stored =
        """
        {"id":7319422148110589953,"tenant_id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","domain_id":"0193a7c2-0000-7000-8000-00000000d001","slug":"autumn","title":"Autumn sale","target_url":"https://shop.example.com/autumn","routing_rules":"[{\u0022id\u0022:\u0022ios\u0022,\u0022when\u0022:{\u0022platform\u0022:[\u0022ios\u0022]},\u0022then\u0022:{\u0022action\u0022:\u0022AppOrStore\u0022,\u0022store_url\u0022:\u0022https://apps.apple.com/app/id1\u0022,\u0022interstitial\u0022:\u0022Auto\u0022}}]","og_meta":"{}","utm":"{\u0022utm_source\u0022:\u0022newsletter\u0022}","tags":["q4"],"is_active":true,"expires_at":"2026-12-31T23:00:00+00:00","created_at":"0001-01-01T00:00:00+00:00","updated_at":"0001-01-01T00:00:00+00:00","version":2}
        """;

    private static readonly DateTimeOffset Created = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Changed = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Updated = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AVersion_IsStoredInTheFormOfTheEarlierReleases()
    {
        Link link = Current(version: 2);
        link.CreatedAt = default;
        link.UpdatedAt = default;

        Assert.Equal(Stored, LinkRevisions.Create(link, changedBy: null, changeNote: null, Changed).Snapshot);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void AStoredVersion_IsReadAsTheLink_WithItsOwnTimes(int newest, bool isOlder)
    {
        Link? state = LinkRevisions.Read(Revision(Stored), Current(newest));

        Assert.NotNull(state);
        Assert.Equal(7319422148110589953, state.Id);
        Assert.Equal(2, state.Version);
        Assert.Equal("Autumn sale", state.Title);
        Assert.Contains("AppOrStore", state.RoutingRules, StringComparison.Ordinal);
        Assert.Equal(["q4"], state.Tags);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero), state.ExpiresAt);

        // The document has the times from before its own write.
        Assert.Equal(Created, state.CreatedAt);
        Assert.Equal(isOlder ? Changed : Updated, state.UpdatedAt);
    }

    [Fact]
    public void AVersion_IsNotUpdatedBeforeTheLinkWasCreated()
    {
        // The row of the first version gets its time a moment before the link does.
        LinkVersion first = Revision(Stored);
        first.ChangedAt = Created.AddMilliseconds(-120);

        Assert.Equal(Created, LinkRevisions.Read(first, Current(version: 3))?.UpdatedAt);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("not JSON")]
    [InlineData("""{"id":7319422148110589953,"version":1}""")]
    [InlineData("""{"id":1,"version":2}""")]
    [InlineData("""{"id":7319422148110589953,"version":2,"tags":"q4"}""")]
    public void ADocumentThatIsNotThisVersion_GivesNoLink(string document) =>
        Assert.Null(LinkRevisions.Read(Revision(document), Current(version: 2)));

    private static LinkVersion Revision(string document) =>
        new() { LinkId = 7319422148110589953, Version = 2, ChangedAt = Changed, Snapshot = document };

    /// <summary>The link as it is now.</summary>
    private static Link Current(int version) => new()
    {
        Id = 7319422148110589953,
        TenantId = Guid.Parse("0193a7c2-5b1e-7c3d-9f00-1234567890ab"),
        DomainId = Guid.Parse("0193a7c2-0000-7000-8000-00000000d001"),
        Slug = "autumn",
        Title = "Autumn sale",
        TargetUrl = "https://shop.example.com/autumn",
        RoutingRules =
            """[{"id":"ios","when":{"platform":["ios"]},"then":{"action":"AppOrStore","store_url":"https://apps.apple.com/app/id1","interstitial":"Auto"}}]""",
        Utm = """{"utm_source":"newsletter"}""",
        Tags = ["q4"],
        ExpiresAt = new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero),
        CreatedAt = Created,
        UpdatedAt = Updated,
        Version = version,
    };
}
