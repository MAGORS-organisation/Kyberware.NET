using System.Collections.ObjectModel;

using Kyberware.Control.Features.Attribution;
using Kyberware.Crypto;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;

using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// <c>POST /api/v1/claim-codes</c> stores a click identifier, so it follows the consent mode of the tenant and of the domain
/// of the click. A code that this mode does not allow could never be redeemed.
/// </summary>
public sealed class IssueClaimCodeTests : IDisposable
{
    private const long Clicked = 77;
    private const long Named = 88;

    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly FakeAttributionStore _store = new();
    private readonly FakeClickLookup _clicks = new();
    private readonly ObservedAttributionMetrics _metrics = new();
    private readonly ClickIdCodec _clickIds = new(
        "unit-test-click-id-permutation-key!"u8.ToArray(),
        "unit-test-click-id-mac-key-000000!!"u8.ToArray());

    public void Dispose() => _metrics.Dispose();

    [Theory]
    [InlineData(ConsentMode.Full, true)]
    [InlineData(ConsentMode.AggregateOnly, false)]
    [InlineData(ConsentMode.Off, false)]
    public async Task Issue_FollowsTheConsentModeOfTheTenant(ConsentMode mode, bool issued)
    {
        _store.TenantConsentMode = mode;
        AddLink(Clicked, domain: null);

        await AssertAsync(StoredClick(), linkId: null, issued, storedLink: Clicked);
    }

    /// <summary>The server of a customer can name a wrong link. The stored click knows its own.</summary>
    [Theory]
    [InlineData(null, ConsentMode.Off, true)]
    [InlineData(ConsentMode.AggregateOnly, null, false)]
    [InlineData(ConsentMode.Off, null, false)]
    public async Task Issue_FollowsTheDomainOfTheStoredClick(ConsentMode? clicked, ConsentMode? named, bool issued)
    {
        AddLink(Clicked, clicked);
        AddLink(Named, named);

        await AssertAsync(StoredClick(), Named, issued, storedLink: Clicked);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(ConsentMode.AggregateOnly, false)]
    public async Task Issue_WhileTheClickIsNotStored_FollowsTheDomainOfTheNamedLink(ConsentMode? named, bool issued)
    {
        _store.AddDomainConsentOverride(Tenant, ConsentMode.AggregateOnly);
        AddLink(Named, named);

        await AssertAsync(_clickIds.New(Now), Named, issued, storedLink: Named);
    }

    /// <summary>Nothing names the link, or the clicked one is quarantined or deleted since.</summary>
    [Theory]
    [InlineData("not stored", null, true)]
    [InlineData("not stored", ConsentMode.AggregateOnly, false)]
    [InlineData("not an identifier", null, true)]
    [InlineData("not an identifier", ConsentMode.AggregateOnly, false)]
    [InlineData("link is gone", ConsentMode.AggregateOnly, false)]
    public async Task Issue_WhenTheLinkIsNotFound_TheStrictestDomainDecides(string click, ConsentMode? strictest, bool issued)
    {
        if (strictest is { } mode)
        {
            _store.AddDomainConsentOverride(Tenant, mode);
        }

        string clickId = click switch
        {
            "not stored" => _clickIds.New(Now),
            "link is gone" => StoredClick(),
            _ => "test-1",
        };

        await AssertAsync(clickId, linkId: null, issued, storedLink: null);
    }

    [Fact]
    public async Task Issue_ForAClickOfAnotherTenant_IsNotFound()
    {
        ClaimCodeIssueOutcome outcome = await IssueAsync(StoredClick(Guid.NewGuid()), linkId: null);

        Assert.Equal(new ClaimCodeIssueOutcome(ClaimCodeIssueStatus.ClickNotFound, Response: null), outcome);
        Assert.Empty(_store.ClaimCodes);
    }

    [Fact]
    public async Task Issue_ForALinkThatDoesNotExist_IsNotFound()
    {
        ClaimCodeIssueOutcome outcome = await IssueAsync(_clickIds.New(Now), linkId: 404);

        Assert.Equal(new ClaimCodeIssueOutcome(ClaimCodeIssueStatus.LinkNotFound, Response: null), outcome);
        Assert.Empty(_store.ClaimCodes);
    }

    private async Task AssertAsync(string clickId, long? linkId, bool issued, long? storedLink)
    {
        ClaimCodeIssueOutcome outcome = await IssueAsync(clickId, linkId);

        Assert.Equal(["kyberware.attribution.claim_code:" + (issued ? "issued" : "consent_mode")], _metrics.Outcomes);

        if (!issued)
        {
            Assert.Equal(new ClaimCodeIssueOutcome(ClaimCodeIssueStatus.ForbiddenByConsentMode, Response: null), outcome);
            Assert.Empty(_store.ClaimCodes);
            return;
        }

        Assert.Equal(ClaimCodeIssueStatus.Issued, outcome.Status);
        Assert.NotNull(outcome.Response);
        ClaimCodeRecord stored = Assert.Single(_store.ClaimCodes);
        Assert.Equal(clickId, stored.ClickId);
        Assert.Equal(storedLink, stored.LinkId);
    }

    private Task<ClaimCodeIssueOutcome> IssueAsync(string clickId, long? linkId)
    {
        IOptions<AttributionOptions> options = Options.Create(new AttributionOptions());
        var claimCodes = new ClaimCodeService(
            _store,
            new ClaimCodeGenerator("unit-test-claim-code-secret-0123456"u8.ToArray()),
            new ControlTestClock(Now),
            _metrics.Instruments,
            options);

        return new IssueClaimCode(_store, _clickIds, _clicks, claimCodes, _metrics.Instruments, options)
            .ExecuteAsync(Tenant, clickId, linkId, TestContext.Current.CancellationToken);
    }

    private string StoredClick(Guid? tenant = null)
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-1);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(new ClickRecord
        {
            Id = Guid.NewGuid(),
            OccurredAt = clickedAt,
            TenantId = tenant ?? Tenant,
            LinkId = Clicked,
            ClickId = clickId,
        });

        return clickId;
    }

    private void AddLink(long id, ConsentMode? domain) => _store.AddLink(new AttributedLink(
        id,
        Tenant,
        "/open",
        Campaign: null,
        Title: null,
        ReadOnlyDictionary<string, string>.Empty,
        DomainConsentMode: domain));
}
