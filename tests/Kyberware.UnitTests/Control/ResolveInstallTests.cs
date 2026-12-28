using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Control.Features.Attribution;
using Kyberware.Crypto;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// <c>POST /v1/resolve</c> — the deferred deep linking decision.
/// Three properties are enforced by the use case rather than hoped for: consent is an input and not
/// a filter, one installation gets one attribution, and one click is worth one installation. Every
/// decision, including every refusal, has to leave behind an evidence document that explains it —
/// the evidence exists because a disputed attribution has no other defence.
/// </summary>
public sealed class ResolveInstallTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid OtherTenant = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private static readonly Guid App = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly SdkCaller Caller = new(Tenant, App, Guid.Parse("33333333-3333-3333-3333-333333333333"));

    private readonly FakeAttributionStore _store = new();
    private readonly FakeClickLookup _clicks = new();
    private readonly ObservedAttributionMetrics _metrics = new();
    private readonly ControlTestClock _clock = new(Now);
    private readonly ClickIdCodec _clickIds = new(
        "unit-test-click-id-permutation-key!"u8.ToArray(),
        "unit-test-click-id-mac-key-000000!!"u8.ToArray());

    private readonly ClaimCodeGenerator _claimCodeGenerator = new("unit-test-claim-code-secret-0123456"u8.ToArray());

    private readonly AttributionOptions _options = new();

    public void Dispose() => _metrics.Dispose();

    /// <summary>
    /// The Android install referrer carries <c>dl_cid</c>, the click exists and belongs to
    /// the caller: a deterministic match at confidence exactly 1.00, never an approximation.
    /// </summary>
    [Fact]
    public async Task Resolve_InstallReferrerCarryingAClickId_IsADeterministicMatch()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-12);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt));
        _store.AddLink(new AttributedLink(
            77,
            Tenant,
            "/summer",
            "summer-2026",
            "Summer sale",
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["utm_source"] = "google-play",
            })));

        ResolveOutcome outcome = await ResolveAsync(Request(referrer: Referrer(clickId)));

        ResolveResponseDto response = Assert.IsType<ResolveResponseDto>(outcome.Response);

        Assert.Null(outcome.ClaimCodeError);
        Assert.True(response.Matched);
        Assert.Equal(MatchTypeNames.InstallReferrer, response.MatchType);
        Assert.Equal(1.00m, response.Confidence);
        Assert.Equal(clickId, response.ClickId);
        Assert.Equal("77", response.Link?.Id);
        Assert.Equal("/summer", response.Link?.DeeplinkPath);
        Assert.Equal("summer-2026", response.Link?.Campaign);
        Assert.Equal("google-play", response.Params["utm_source"]);

        // The row has to explain itself afterwards.
        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionStrategyNames.InstallReferrer, evidence[AttributionEvidence.StrategyKey]);
        Assert.Equal(ConsentGate.ReasonFullWithConsent, evidence[AttributionEvidence.ConsentKey]);
        Assert.Equal("12", evidence[AttributionEvidence.ElapsedMinutesKey]);
        Assert.Equal(
            clickedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            evidence[AttributionEvidence.ClickOccurredAtKey]);

        // The webhook that tells the tenant's systems about it, written in the same transaction
        // as the attribution.
        Assert.Single(_store.OutboxEvents);
        Assert.Equal(WebhookEvents.AttributionCreated, _store.OutboxEvents[0].EventType);
    }

    [Fact]
    public async Task Resolve_DeferredDeeplink_PrefersRuleDeeplinkPathOverLinkDefault()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-12);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt, deeplinkPath: "/rule-promo"));
        _store.AddLink(new AttributedLink(
            77,
            Tenant,
            "/default-home",
            "summer-2026",
            "Summer sale",
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal))));

        ResolveOutcome outcome = await ResolveAsync(Request(referrer: Referrer(clickId)));

        ResolveResponseDto response = Assert.IsType<ResolveResponseDto>(outcome.Response);

        Assert.True(response.Matched);
        Assert.Equal("/rule-promo", response.Link?.DeeplinkPath);
    }

    [Fact]
    public async Task Resolve_InstallReferrer_LooksTheClickUpInsideABoundedWindow()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-12);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt));

        _ = await ResolveAsync(Request(referrer: Referrer(clickId)));

        // The identifier carries its own timestamp so the query can prune partitions. A
        // lookup without a time bound is the debt that only becomes visible after months of data.
        Assert.Equal(1, _clicks.ClickIdLookups);
        Assert.NotNull(_clicks.LastClickIdWindow);

        (DateTimeOffset from, DateTimeOffset to) = _clicks.LastClickIdWindow!.Value;

        Assert.Equal(clickedAt.AddMinutes(-_options.ClickWindowMinutes), from);
        Assert.Equal(clickedAt.AddMinutes(_options.ClickWindowMinutes), to);
    }

    /// <summary>An organic install is not an error; the application simply carries on.</summary>
    [Fact]
    public async Task Resolve_ReferrerWithoutAClickId_IsNoneAndNotAnError()
    {
        ResolveOutcome outcome = await ResolveAsync(Request(referrer: "utm_source=google-play&utm_medium=organic"));

        ResolveResponseDto response = Assert.IsType<ResolveResponseDto>(outcome.Response);

        Assert.Null(outcome.ClaimCodeError);
        Assert.False(response.Matched);
        Assert.Equal(MatchTypeNames.None, response.MatchType);
        Assert.Equal(0m, response.Confidence);
        Assert.Null(response.ClickId);
        Assert.Null(response.Link);

        // A refusal is a decision, and it is recorded with the reason it was refused for.
        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionReasons.NoStrategyMatched, evidence[AttributionEvidence.ReasonKey]);
        Assert.Equal(AttributionReasons.NoClickId, evidence["refused." + AttributionStrategyNames.InstallReferrer]);
    }

    [Fact]
    public async Task Resolve_ClickIdThatNoClickMatches_IsNoneWithTheReasonRecorded()
    {
        string clickId = _clickIds.New(Now.AddMinutes(-3));

        ResolveOutcome outcome = await ResolveAsync(Request(referrer: Referrer(clickId)));

        Assert.False(outcome.Response!.Matched);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionReasons.ClickNotFound, evidence["refused." + AttributionStrategyNames.InstallReferrer]);
    }

    /// <summary>
    /// The edge node writes the clicks in batches after the redirect. A web page that asks for its match immediately must
    /// not get the final answer that there is none.
    /// </summary>
    [Fact]
    public async Task Resolve_AClickThatIsStoredAMomentLater_IsAMatch()
    {
        DateTimeOffset clickedAt = Now.AddMilliseconds(-300);
        string clickId = _clickIds.New(clickedAt);
        ImpatientClock clock = new();
        _clicks.AddAfter(lookups: 2, Click(clickId, clickedAt));
        _store.AddLink(Link());

        ResolveOutcome outcome = await ResolveAsync(Request(platform: "other", referrer: Referrer(clickId)), clock);

        Assert.True(outcome.Response!.Matched);
        Assert.Equal(clickId, outcome.Response.ClickId);
        Assert.Equal(3, _clicks.ClickIdLookups);
        Assert.InRange(clock.Waited, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(0)]
    [InlineData(60_000)] // The clock of the edge node can be ahead.
    public async Task Resolve_AClickThatIsNeverStored_IsWaitedForUntilItIsTwoSecondsOld(int clickedAt)
    {
        string clickId = _clickIds.New(Now.AddMilliseconds(clickedAt));
        ImpatientClock clock = new();

        ResolveOutcome outcome = await ResolveAsync(Request(platform: "other", referrer: Referrer(clickId)), clock);

        Assert.False(outcome.Response!.Matched);
        Assert.InRange(clock.Waited, TimeSpan.FromMilliseconds(1_500), TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Resolve_AnOlderClickThatIsNotStored_IsNotWaitedFor()
    {
        string clickId = _clickIds.New(Now.AddSeconds(-3));
        ImpatientClock clock = new();

        ResolveOutcome outcome = await ResolveAsync(Request(platform: "other", referrer: Referrer(clickId)), clock);

        Assert.False(outcome.Response!.Matched);
        Assert.Equal((1, TimeSpan.Zero), (_clicks.ClickIdLookups, clock.Waited));
    }

    /// <summary>
    /// A mutated click identifier fails its integrity check, is never matched, and is
    /// recorded as tampered rather than as an ordinary miss.
    /// </summary>
    [Fact]
    public async Task Resolve_TamperedClickId_IsRecordedAsTamperedAndNeverMatched()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-5);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt));

        char[] mutated = clickId.ToCharArray();
        mutated[7] = mutated[7] == 'a' ? 'b' : 'a';

        ResolveOutcome outcome = await ResolveAsync(Request(referrer: Referrer(new string(mutated))));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(0, _clicks.ClickIdLookups);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal("true", evidence[AttributionEvidence.TamperedKey]);
        Assert.Equal(AttributionReasons.TamperedClickId, evidence["refused." + AttributionStrategyNames.InstallReferrer]);
    }

    [Fact]
    public async Task Resolve_ClickBelongingToAnotherTenant_IsNoneRatherThanARefusal()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt) with { TenantId = OtherTenant });

        ResolveOutcome outcome = await ResolveAsync(Request(referrer: Referrer(clickId)));

        // A 403 would confirm that the identifier exists.
        Assert.False(outcome.Response!.Matched);
        Assert.Null(outcome.ClaimCodeError);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionReasons.ForeignTenant, evidence["refused." + AttributionStrategyNames.InstallReferrer]);
    }

    /// <summary>The second call for one installation re-reads the decision; it never writes a second one.</summary>
    [Fact]
    public async Task Resolve_SameInstallTwice_IsIdempotentAndWritesOneAttribution()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-8);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt));
        _store.AddLink(new AttributedLink(77, Tenant, "/summer", "summer-2026", "Summer sale",
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal))));

        ResolveRequestDto request = Request(referrer: Referrer(clickId));

        ResolveOutcome first = await ResolveAsync(request);

        _clock.Now = Now.AddMinutes(30);

        ResolveOutcome second = await ResolveAsync(request);

        Assert.Single(_store.Attributions);
        Assert.Single(_store.Installs);
        Assert.Single(_store.OutboxEvents);

        // The answer is the stored decision, byte for byte — including the parameters, which come
        // from the link and never from what the caller presented.
        Assert.Equal(first.Response!.MatchType, second.Response!.MatchType);
        Assert.Equal(first.Response.Confidence, second.Response.Confidence);
        Assert.Equal(first.Response.ClickId, second.Response.ClickId);
        Assert.Equal(first.Response.Link?.Id, second.Response.Link?.Id);
    }

    /// <summary>One click is worth one installation, and the first one wins.</summary>
    [Fact]
    public async Task Resolve_TwoInstallsPresentingOneClickId_OnlyTheFirstIsAttributed()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-6);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt));

        ResolveOutcome first = await ResolveAsync(Request(installId: "install-A", referrer: Referrer(clickId)));
        ResolveOutcome second = await ResolveAsync(Request(installId: "install-B", referrer: Referrer(clickId)));

        Assert.True(first.Response!.Matched);
        Assert.Equal(MatchTypeNames.InstallReferrer, first.Response.MatchType);

        Assert.False(second.Response!.Matched);
        Assert.Equal(MatchTypeNames.None, second.Response.MatchType);
        Assert.Null(second.Response.ClickId);

        Assert.Equal(2, _store.Attributions.Count);

        AttributionRecord loser = _store.Attributions[1];

        // The refusal names the identifier it wanted, in the evidence document rather than in the
        // indexed column — writing it there is exactly what the unique index just refused.
        Assert.Null(loser.ClickId);
        Assert.Equal(MatchTypeNames.None, loser.MatchType);

        Dictionary<string, string> evidence = EvidenceOf(loser);

        Assert.Equal(AttributionReasons.ClickAlreadyClaimed, evidence[AttributionEvidence.ReasonKey]);
        Assert.Equal(clickId, evidence["refused_click_id"]);

        // Only the winner is announced.
        Assert.Single(_store.OutboxEvents);
    }

    [Fact]
    public async Task Resolve_ClaimCodeWhoseClickWasAlreadyClaimed_ConsumesTheClaimCode()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-5);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));

        ResolveOutcome winner = await ResolveAsync(Request(installId: "install-winner", referrer: Referrer(clickId)));
        Assert.True(winner.Response!.Matched);

        ClaimCodeCredential credential = _claimCodeGenerator.Create();
        var record = new ClaimCodeRecord
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant,
            CodeHash = credential.Hash,
            ClickId = clickId,
            LinkId = 77,
            ExpiresAt = Now.AddMinutes(30),
            CreatedAt = Now,
        };
        _store.AddClaimCode(record);

        ResolveOutcome loser = await ResolveAsync(Request(installId: "install-loser", claimCode: credential.Code));

        Assert.False(loser.Response!.Matched);
        Assert.Contains(record.Id, _store.ConsumedClaimCodes);
    }

    [Fact]
    public async Task Resolve_WhenDomainConsentOverrideRestrictsMatchedLink_ReturnsConsentMissing()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));
        _store.AddLink(new AttributedLink(
            Id: 77,
            TenantId: Tenant,
            DeeplinkPath: "/eu-only",
            Campaign: "eu",
            Title: "EU",
            Parameters: ReadOnlyDictionary<string, string>.Empty,
            DomainConsentMode: ConsentMode.AggregateOnly));

        ResolveOutcome outcome = await ResolveAsync(Request(installId: "install-eu", referrer: Referrer(clickId)));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.None, outcome.Response.MatchType);
        Assert.True(outcome.Response.ExpiresIn > 0);
    }

    [Fact]
    public async Task Resolve_WhenDomainConsentOverrideRestrictsMatchedLink_DoesNotKeepTheReferrer()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));
        _store.AddLink(new AttributedLink(
            Id: 77,
            TenantId: Tenant,
            DeeplinkPath: "/eu-only",
            Campaign: "eu",
            Title: "EU",
            Parameters: ReadOnlyDictionary<string, string>.Empty,
            DomainConsentMode: ConsentMode.AggregateOnly));

        _ = await ResolveAsync(Request(installId: "install-eu", referrer: Referrer(clickId)));

        // The domain of the clicked link allows no click-to-install linkage, so the referrer is a
        // click identifier there is no basis to keep, exactly as when the tenant gives no consent.
        Install install = Assert.Single(_store.Installs);
        Assert.Null(install.RawReferrer);
    }

    [Fact]
    public async Task Resolve_WhenAlreadyAttributed_DoesNotStoreALaterReferrer()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-3);
        string claimedClickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(claimedClickId, clickedAt));
        _store.AddLink(new AttributedLink(
            Id: 77,
            TenantId: Tenant,
            DeeplinkPath: "/open",
            Campaign: "spring",
            Title: "Open",
            Parameters: ReadOnlyDictionary<string, string>.Empty));

        ClaimCodeCredential credential = _claimCodeGenerator.Create();
        _store.AddClaimCode(new ClaimCodeRecord
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant,
            CodeHash = credential.Hash,
            ClickId = claimedClickId,
            LinkId = 77,
            ExpiresAt = Now.AddMinutes(30),
            CreatedAt = Now,
        });

        ResolveOutcome first = await ResolveAsync(Request(installId: "install-twice", claimCode: credential.Code));
        Assert.True(first.Response!.Matched);

        // A later call reports a referrer for a click on a domain that forbids the linkage. The
        // decision is already final, so this referrer is no evidence of it and has no basis to stay.
        DateTimeOffset laterAt = Now.AddMinutes(-2);
        string laterClickId = _clickIds.New(laterAt);
        _clicks.Add(Click(laterClickId, laterAt) with { LinkId = 88 });
        _store.AddLink(new AttributedLink(
            Id: 88,
            TenantId: Tenant,
            DeeplinkPath: "/eu-only",
            Campaign: "eu",
            Title: "EU",
            Parameters: ReadOnlyDictionary<string, string>.Empty,
            DomainConsentMode: ConsentMode.AggregateOnly));

        _ = await ResolveAsync(Request(installId: "install-twice", referrer: Referrer(laterClickId)));

        Install install = Assert.Single(_store.Installs);
        Assert.Null(install.RawReferrer);
    }

    /// <summary>
    /// A match stays stored until the erasure, but an application gets it only when a new match is permitted too. The
    /// SDKs of 1.0.0-a1 to 1.0.0-a3 would store it on the device again.
    /// </summary>
    [Theory]
    [InlineData(false, ConsentMode.Full, null, true)]
    [InlineData(null, ConsentMode.Full, null, true)]
    [InlineData(true, ConsentMode.AggregateOnly, null, true)]
    [InlineData(true, ConsentMode.Full, ConsentMode.AggregateOnly, true)]
    [InlineData(true, ConsentMode.Full, ConsentMode.Off, true)]
    [InlineData(true, ConsentMode.Full, ConsentMode.AggregateOnly, false)]
    public async Task Resolve_WhenANewMatchIsNotPermitted_DoesNotGiveOutTheStoredOne(
        bool? attribution,
        ConsentMode tenant,
        ConsentMode? domain,
        bool linkIsFound)
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-3);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));
        Assert.True((await ResolveAsync(Request(referrer: Referrer(clickId)))).Response!.Matched);

        _store.TenantConsentMode = tenant;

        if (linkIsFound)
        {
            _store.AddLink(new AttributedLink(
                77,
                Tenant,
                "/summer",
                "summer-2026",
                "Summer sale",
                ReadOnlyDictionary<string, string>.Empty,
                DomainConsentMode: domain));
        }
        else if (domain is { } stricter)
        {
            // Nobody knows the domain of the click anymore, so the strictest one of the tenant decides.
            _store.AddDomainConsentOverride(Tenant, stricter);
        }

        ResolveOutcome outcome = await ResolveAsync(Request(
            consent: new ConsentDto { Analytics = true, Attribution = attribution ?? false, Ts = Now },
            withoutConsentSignal: attribution is null));

        Assert.Null(outcome.ClaimCodeError);
        AssertNoMatch(outcome.Response!);
        Assert.Equal(clickId, Assert.Single(_store.Attributions).ClickId);
    }

    [Fact]
    public async Task Resolve_WhenTheConsentIsGivenAgain_GivesTheStoredMatchBack()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-3);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));

        _ = await ResolveAsync(Request(referrer: Referrer(clickId)));
        ResolveOutcome withdrawn = await ResolveAsync(Request(withoutConsentSignal: true));
        ResolveOutcome givenAgain = await ResolveAsync(Request());

        AssertNoMatch(withdrawn.Response!);
        Assert.Equal(clickId, givenAgain.Response!.ClickId);
        Assert.Equal(MatchTypeNames.InstallReferrer, Assert.Single(_store.Attributions).MatchType);
    }

    /// <summary>
    /// An application can call twice at the same time, for example when the user answers the consent dialog during the
    /// first launch. The call without the consent then finds the match of the other one only when it writes.
    /// </summary>
    [Fact]
    public async Task Resolve_WhenACallWithTheConsentIsFaster_DoesNotGiveItsMatchToTheCallWithoutIt()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-3);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));
        ResolveOutcome? faster = null;
        _store.BeforeNextWrite = async () => faster = await ResolveAsync(Request(referrer: Referrer(clickId)));

        ResolveOutcome slower = await ResolveAsync(Request(withoutConsentSignal: true));

        Assert.Equal(clickId, faster!.Response!.ClickId);
        AssertNoMatch(slower.Response!);
        Assert.Equal(clickId, Assert.Single(_store.Attributions).ClickId);
    }

    /// <summary>
    /// A browser keeps its <c>install_id</c>, so the web SDK presents clicks from after the first contact. This is
    /// why the time of a click is not compared with the first open.
    /// </summary>
    [Fact]
    public async Task Resolve_AReturningVisitorOfTheWebSdk_IsCreditedToTheLaterClick()
    {
        _ = await ResolveAsync(Request(installId: "browser"));
        DateTimeOffset clickedAt = Now.AddDays(3);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));
        _clock.Now = clickedAt.AddSeconds(2);

        ResolveOutcome outcome = await ResolveAsync(Request(installId: "browser", referrer: Referrer(clickId)));

        Assert.True(outcome.Response!.Matched);
        Assert.Equal(clickId, Assert.Single(_store.Attributions).ClickId);
    }

    /// <summary>
    /// The consent mode <c>off</c> stores no identifier. The answer is the one for a missing consent, so the SDKs need
    /// no change, and a match from the time before is not read either.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_WhenTheTenantIsOff_ReadsAndStoresNothing(bool matchedBefore)
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));
        ResolveRequestDto request = Request(referrer: Referrer(clickId), claimCode: AddClaimCode(clickId), loginKey: "buyer-77");

        if (matchedBefore)
        {
            Assert.True((await ResolveAsync(request)).Response!.Matched);
        }

        int rows = matchedBefore ? 1 : 0;
        _store.TenantConsentMode = ConsentMode.Off;

        ResolveOutcome outcome = await ResolveAsync(request);

        Assert.Null(outcome.ClaimCodeError);
        Assert.False(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.None, outcome.Response.MatchType);
        Assert.Null(outcome.Response.ClickId);
        Assert.Equal((int)TimeSpan.FromDays(_options.MaxReferrerAgeDays).TotalSeconds, outcome.Response.ExpiresIn);
        Assert.Equal(rows, _store.Installs.Count);
        Assert.Equal(rows, _store.Attributions.Count);
        Assert.Equal(rows, _store.OutboxEvents.Count);
        Assert.Empty(_store.LoginKeys);
        Assert.Empty(_store.ConsumedClaimCodes);
        Assert.Equal(["kyberware.attribution.rejected:consent_off"], _metrics.Outcomes);
    }

    /// <summary>
    /// A quarantined link is hidden, a deleted one is gone, and a claim code can name a click that is not stored.
    /// The strictest domain of the tenant decides then.
    /// </summary>
    [Theory]
    [InlineData("referrer")]
    [InlineData("claim code")]
    public async Task Resolve_WhenTheClickedLinkIsNotFound_TheStrictestDomainDecides(string evidence)
    {
        _store.AddDomainConsentOverride(Tenant, ConsentMode.AggregateOnly);
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);
        string? code = null;

        if (evidence == "referrer")
        {
            _clicks.Add(Click(clickId, clickedAt));
        }
        else
        {
            code = AddClaimCode(clickId);
        }

        ResolveOutcome outcome = await ResolveAsync(
            code is null ? Request(referrer: Referrer(clickId)) : Request(claimCode: code));

        Assert.False(outcome.Response!.Matched);
        Assert.Null(Assert.Single(_store.Attributions).ClickId);
        Assert.Null(Assert.Single(_store.Installs).RawReferrer);
        Assert.Empty(_store.OutboxEvents);
        Assert.Empty(_store.ConsumedClaimCodes);
    }

    /// <summary>
    /// The server of a customer can ask for a claim code with the click alone, and it can also name a wrong link. The
    /// stored click knows its link.
    /// </summary>
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, ConsentMode.AggregateOnly, false)]
    [InlineData(88L, null, true)]
    [InlineData(88L, ConsentMode.AggregateOnly, false)]
    public async Task Resolve_ClaimCode_FollowsTheLinkAndTheDomainOfItsClick(
        long? namedLink,
        ConsentMode? clickedDomain,
        bool matches)
    {
        _store.AddDomainConsentOverride(Tenant, ConsentMode.AggregateOnly);
        AddLink(77, clickedDomain);
        AddLink(88, clickedDomain is null ? ConsentMode.AggregateOnly : null);
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));

        ResolveOutcome outcome = await ResolveAsync(Request(claimCode: AddClaimCode(clickId, namedLink)));

        Assert.Equal(matches, outcome.Response!.Matched);
        AttributionRecord stored = Assert.Single(_store.Attributions);
        Assert.Equal(matches ? 77 : null, stored.LinkId);
        Assert.Equal(matches ? clickId : null, stored.ClickId);

        void AddLink(long id, ConsentMode? domain) => _store.AddLink(new AttributedLink(
            id,
            Tenant,
            "/summer",
            "summer-2026",
            "Summer sale",
            ReadOnlyDictionary<string, string>.Empty,
            DomainConsentMode: domain));
    }

    [Fact]
    public async Task Resolve_ClaimCodeForAClickOfAnotherTenant_IsNotCredited()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt) with { TenantId = Guid.NewGuid() });

        ResolveOutcome outcome = await ResolveAsync(Request(claimCode: AddClaimCode(clickId)));

        Assert.False(outcome.Response!.Matched);
        Assert.Null(Assert.Single(_store.Attributions).ClickId);
        Assert.Empty(_store.ConsumedClaimCodes);
    }

    /// <summary>
    /// A referrer without a match can still name a click, and nobody knows the domain of that click. A routing rule
    /// can put the click identifier under any key.
    /// </summary>
    [Theory]
    [InlineData("dl_cid", false)]
    [InlineData("dl_cid", true)]
    [InlineData("aff_sub", true)]
    public async Task Resolve_ReferrerWithoutAMatch_IsKeptOnlyWhenNoDomainIsStricter(string key, bool stricterDomain)
    {
        if (stricterDomain)
        {
            _store.AddDomainConsentOverride(Tenant, ConsentMode.AggregateOnly);
        }

        string referrer = Referrer(_clickIds.New(Now.AddMinutes(-4))).Replace("dl_cid", key, StringComparison.Ordinal);

        ResolveOutcome outcome = await ResolveAsync(Request(referrer: referrer));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(stricterDomain ? null : referrer, Assert.Single(_store.Installs).RawReferrer);
    }

    [Fact]
    public async Task Resolve_WhenInstallReferrerMatchesWithConsent_KeepsTheReferrer()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-4);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt));

        ResolveOutcome outcome = await ResolveAsync(Request(installId: "install-ok", referrer: Referrer(clickId)));

        Assert.True(outcome.Response!.Matched);
        Install install = Assert.Single(_store.Installs);
        Assert.Equal(Referrer(clickId), install.RawReferrer);
    }

    [Fact]
    public async Task Resolve_ClaimCode_PreservesPerRuleDeeplinkPathFromClickEvent()
    {
        DateTimeOffset clickedAt = Now.AddMinutes(-3);
        string clickId = _clickIds.New(clickedAt);
        _clicks.Add(Click(clickId, clickedAt, deeplinkPath: "/ios/variant-b"));

        _store.AddLink(new AttributedLink(
            Id: 77,
            TenantId: Tenant,
            DeeplinkPath: "/default",
            Campaign: "ab-test",
            Title: "AB",
            Parameters: ReadOnlyDictionary<string, string>.Empty));

        ClaimCodeCredential credential = _claimCodeGenerator.Create();
        _store.AddClaimCode(new ClaimCodeRecord
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant,
            CodeHash = credential.Hash,
            ClickId = clickId,
            LinkId = 77,
            ExpiresAt = Now.AddMinutes(30),
            CreatedAt = Now,
        });

        ResolveOutcome outcome = await ResolveAsync(Request(installId: "install-ios-rule", claimCode: credential.Code));

        Assert.True(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.ClaimCode, outcome.Response.MatchType);
        Assert.Equal("/ios/variant-b", outcome.Response.Link?.DeeplinkPath);
    }

    [Fact]
    public async Task Resolve_OverlongLoginKey_IsRejectedAsNoLoginKey()
    {
        _options.Strategies.Add(AttributionStrategyNames.Login);

        ResolveOutcome outcome = await ResolveAsync(Request(installId: "install-long-login", loginKey: new string('a', 257)));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.None, outcome.Response.MatchType);
    }

    /// <summary>
    /// The probabilistic module is off, and the caller sent signals anyway. They are
    /// discarded with the request: nothing reads them, so nothing can store them.
    /// </summary>
    [Fact]
    public async Task Resolve_ProbabilisticModuleDisabled_DiscardsTheSignalsAndAnswersNone()
    {
        _options.Probabilistic.Enabled = false;
        _options.Strategies.Add(AttributionStrategyNames.InstallReferrer);
        _options.Strategies.Add(AttributionStrategyNames.Probabilistic);

        _clicks.Add(Click("some-other-click", Now.AddMinutes(-2)) with
        {
            IpPrefix = "203.0.113.0/24",
            Language = "en",
            OsVersion = "17.5",
        });

        ResolveOutcome outcome = await ResolveAsync(Request(signals: Signals()));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.None, outcome.Response.MatchType);

        // The strongest available assertion that the signals were never processed: no candidate
        // query happened at all.
        Assert.Equal(0, _clicks.CandidateQueries);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(
            AttributionReasons.ProbabilisticUnavailable,
            evidence["refused." + AttributionStrategyNames.Probabilistic]);

        Assert.DoesNotContain(evidence.Keys, key => key.StartsWith(AttributionEvidence.SignalKeyPrefix, StringComparison.Ordinal));
    }

    /// <summary>The module is on, but the visitor refused attribution consent. Same answer.</summary>
    [Fact]
    public async Task Resolve_WithoutAttributionConsent_ProcessesNoSignalsAndLooksUpNoClick()
    {
        _options.Probabilistic.Enabled = true;
        _options.Strategies.Add(AttributionStrategyNames.InstallReferrer);
        _options.Strategies.Add(AttributionStrategyNames.Probabilistic);

        DateTimeOffset clickedAt = Now.AddMinutes(-2);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt) with { IpPrefix = "203.0.113.0/24", Language = "en", OsVersion = "17.5" });

        ResolveOutcome outcome = await ResolveAsync(Request(
            referrer: Referrer(clickId),
            signals: Signals(),
            consent: new ConsentDto { Analytics = true, Attribution = false, Ts = Now }));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.None, outcome.Response.MatchType);

        // The answer is not final: the host application may record consent later and the install
        // referrer stays valid for the referrer window, so the SDK is told when to ask again.
        Assert.True(
            outcome.Response.ExpiresIn > 0,
            "a no-match given for want of consent must carry a non-zero expires_in");

        // Without consent no click is looked up at all — consent is an input to the decision, not a
        // filter applied to a finished answer.
        Assert.Equal(0, _clicks.CandidateQueries);
        Assert.Equal(0, _clicks.ClickIdLookups);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionReasons.ConsentMissing, evidence[AttributionEvidence.ReasonKey]);
        Assert.Equal(ConsentGate.ReasonNoAttributionConsent, evidence[AttributionEvidence.ConsentKey]);

        // The referrer is evidence of a linkage there is no basis to keep, so it is not stored.
        Install install = Assert.Single(_store.Installs);
        Assert.Null(install.RawReferrer);
    }

    [Fact]
    public async Task Resolve_WithoutAConsentSignalAtAll_BehavesAsIfAttributionWasRefused()
    {
        _options.Probabilistic.Enabled = true;
        _options.Strategies.Add(AttributionStrategyNames.Probabilistic);

        ResolveOutcome outcome = await ResolveAsync(Request(signals: Signals(), withoutConsentSignal: true));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(0, _clicks.CandidateQueries);
    }

    /// <summary>
    /// A candidate outside the window scores exactly zero, so the answer is <c>none</c> and
    /// never a weak match. The window is enforced twice — the query asks for it and the scorer
    /// insists on it — and this test defeats the first to prove the second.
    /// </summary>
    [Fact]
    public async Task Resolve_ProbabilisticCandidateOutsideTheWindow_IsNoneRatherThanAWeakMatch()
    {
        _options.Probabilistic.Enabled = true;
        _options.Probabilistic.WindowMinutes = 60;
        _options.Strategies.Add(AttributionStrategyNames.Probabilistic);

        // Ninety minutes ago, against a sixty minute window — and otherwise a perfect signal match.
        _clicks.Add(Click("stale-click", Now.AddMinutes(-90)) with
        {
            IpPrefix = "203.0.113.0/24",
            Language = "en",
            OsVersion = "17.5",
            OsFamily = "iOS",
        });

        ResolveOutcome outcome = await ResolveAsync(Request(
            platform: "ios",
            osVersion: "17.5",
            signals: Signals(),
            consent: Consented()));

        Assert.False(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.None, outcome.Response.MatchType);
        Assert.Equal(0m, outcome.Response.Confidence);

        Assert.Equal(1, _clicks.CandidateQueries);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionReasons.OutsideWindow, evidence["refused." + AttributionStrategyNames.Probabilistic]);
    }

    [Fact]
    public async Task Resolve_ProbabilisticCandidateInsideTheWindow_MatchesAndRecordsWhichSignalsAgreed()
    {
        _options.Probabilistic.Enabled = true;
        _options.Probabilistic.WindowMinutes = 60;
        _options.Strategies.Add(AttributionStrategyNames.Probabilistic);

        _clicks.Add(Click("fresh-click", Now.AddMinutes(-10)) with
        {
            LinkId = 77,
            IpPrefix = "203.0.113.0/24",
            Language = "en",
            OsVersion = "17.5",
            OsFamily = "iOS",
        });

        _store.AddLink(new AttributedLink(77, Tenant, "/summer", "summer-2026", "Summer sale",
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal))));

        ResolveOutcome outcome = await ResolveAsync(Request(
            platform: "ios",
            osVersion: "17.5",
            signals: Signals(),
            consent: Consented()));

        Assert.True(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.Probabilistic, outcome.Response.MatchType);

        // A probabilistic decision is never 1.00: that number is reserved for deterministic evidence.
        Assert.True(outcome.Response.Confidence < 1.00m);
        Assert.True(outcome.Response.Confidence >= _options.Probabilistic.MinConfidence);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionStrategyNames.Probabilistic, evidence[AttributionEvidence.StrategyKey]);
        Assert.Equal("3600", evidence[AttributionEvidence.WindowSecondsKey]);
        Assert.Equal("1", evidence[AttributionEvidence.CandidatesKey]);
        Assert.Contains(evidence.Keys, key => key.StartsWith(AttributionEvidence.SignalKeyPrefix, StringComparison.Ordinal));
        Assert.Equal("0.45", evidence[AttributionEvidence.SignalKeyPrefix + "ip_prefix"]);
    }

    /// <summary>
    /// A claim code the user typed after it expired earns a typed error that says so, not a
    /// silent fall-through to a weaker strategy. The user asked a deterministic question.
    /// </summary>
    [Fact]
    public async Task Resolve_ExpiredClaimCode_IsATypedErrorRatherThanNone()
    {
        _options.Strategies.Add(AttributionStrategyNames.ClaimCode);

        ClaimCodeCredential credential = _claimCodeGenerator.Create();

        _store.AddClaimCode(new ClaimCodeRecord
        {
            TenantId = Tenant,
            CodeHash = credential.Hash,
            ClickId = "some-click",
            LinkId = 77,
            CreatedAt = Now.AddHours(-2),
            ExpiresAt = Now.AddHours(-1),
        });

        ResolveOutcome outcome = await ResolveAsync(Request(claimCode: credential.Code));

        Assert.Null(outcome.Response);
        Assert.Equal(ClaimCodeStatus.Expired, outcome.ClaimCodeError);

        // Nothing was written and nothing was spent: asking for a new code is a real remedy.
        Assert.Empty(_store.Attributions);
        Assert.Empty(_store.ConsumedClaimCodes);
    }

    [Fact]
    public async Task Resolve_ValidClaimCode_MatchesAndSpendsTheCodeExactlyOnce()
    {
        _options.Strategies.Add(AttributionStrategyNames.ClaimCode);

        ClaimCodeCredential credential = _claimCodeGenerator.Create();

        _store.AddClaimCode(new ClaimCodeRecord
        {
            TenantId = Tenant,
            CodeHash = credential.Hash,
            ClickId = _clickIds.New(Now.AddMinutes(-10)),
            LinkId = 77,
            CreatedAt = Now.AddMinutes(-10),
            ExpiresAt = Now.AddMinutes(50),
        });

        _store.AddLink(new AttributedLink(77, Tenant, "/summer", "summer-2026", "Summer sale",
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal))));

        ResolveOutcome outcome = await ResolveAsync(Request(claimCode: credential.Code));

        Assert.Null(outcome.ClaimCodeError);
        Assert.True(outcome.Response!.Matched);
        Assert.Equal(MatchTypeNames.ClaimCode, outcome.Response.MatchType);
        Assert.Equal(1.00m, outcome.Response.Confidence);

        // The click is not stored, so the link in the request for the code is the only one.
        Assert.Equal("77", outcome.Response.Link?.Id);
        Assert.Single(_store.ConsumedClaimCodes);
    }

    [Fact]
    public async Task Resolve_ClaimCodeAlreadySpentByAnotherInstall_IsRefusedAsConsumed()
    {
        _options.Strategies.Add(AttributionStrategyNames.ClaimCode);

        ClaimCodeCredential credential = _claimCodeGenerator.Create();

        _store.AddClaimCode(new ClaimCodeRecord
        {
            TenantId = Tenant,
            CodeHash = credential.Hash,
            ClickId = null,
            LinkId = 77,
            CreatedAt = Now.AddMinutes(-10),
            ExpiresAt = Now.AddMinutes(50),
        });

        _store.AddLink(new AttributedLink(77, Tenant, "/summer", "summer-2026", "Summer sale",
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal))));

        ResolveOutcome first = await ResolveAsync(Request(installId: "install-A", claimCode: credential.Code));
        ResolveOutcome second = await ResolveAsync(Request(installId: "install-B", claimCode: credential.Code));

        Assert.True(first.Response!.Matched);
        Assert.Equal(ClaimCodeStatus.Consumed, second.ClaimCodeError);
        Assert.Single(_store.ConsumedClaimCodes);
    }

    [Theory]
    [InlineData("ACDEFG", ClaimCodeStatus.Unknown)]
    [InlineData("!!!!!!", ClaimCodeStatus.Malformed)]
    [InlineData("TOOLONGCODE", ClaimCodeStatus.Malformed)]
    public async Task Resolve_UnusableClaimCode_IsATypedError(string code, ClaimCodeStatus expected)
    {
        _options.Strategies.Add(AttributionStrategyNames.ClaimCode);

        ResolveOutcome outcome = await ResolveAsync(Request(claimCode: code));

        Assert.Null(outcome.Response);
        Assert.Equal(expected, outcome.ClaimCodeError);
    }

    [Fact]
    public async Task Resolve_ClaimCodeOfAnotherTenant_IsNoneRatherThanAnError()
    {
        _options.Strategies.Add(AttributionStrategyNames.ClaimCode);

        ClaimCodeCredential credential = _claimCodeGenerator.Create();

        _store.AddClaimCode(new ClaimCodeRecord
        {
            TenantId = OtherTenant,
            CodeHash = credential.Hash,
            ClickId = "claimed-click",
            CreatedAt = Now.AddMinutes(-10),
            ExpiresAt = Now.AddMinutes(50),
        });

        ResolveOutcome outcome = await ResolveAsync(Request(claimCode: credential.Code));

        // Existence of somebody else's code is not confirmed, so it degrades to "no match".
        Assert.Null(outcome.ClaimCodeError);
        Assert.False(outcome.Response!.Matched);

        Dictionary<string, string> evidence = EvidenceOf(Assert.Single(_store.Attributions));

        Assert.Equal(AttributionReasons.ForeignTenant, evidence["refused." + AttributionStrategyNames.ClaimCode]);
    }

    [Fact]
    public async Task Resolve_StrategiesRunInTheConfiguredOrderAndTheFirstMatchWins()
    {
        _options.Strategies.Add(AttributionStrategyNames.InstallReferrer);
        _options.Strategies.Add(AttributionStrategyNames.Login);

        DateTimeOffset clickedAt = Now.AddMinutes(-3);
        string clickId = _clickIds.New(clickedAt);

        _clicks.Add(Click(clickId, clickedAt));

        ResolveOutcome outcome = await ResolveAsync(Request(referrer: Referrer(clickId), loginKey: "user-42"));

        // The install referrer is first in the order and it matched, so the login strategy never ran.
        Assert.Equal(MatchTypeNames.InstallReferrer, outcome.Response!.MatchType);
        Assert.Equal(0, _clicks.CandidateQueries);
    }

    [Fact]
    public async Task Resolve_NullRequest_Throws() =>
        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await UseCase().ExecuteAsync(null!, Caller, null, TestContext.Current.CancellationToken));

    private async Task<ResolveOutcome> ResolveAsync(ResolveRequestDto request, TimeProvider? clock = null) =>
        await UseCase(clock).ExecuteAsync(
            request,
            Caller,
            IPAddress.Parse("203.0.113.42"),
            TestContext.Current.CancellationToken);

    private ResolveInstall UseCase(TimeProvider? clock = null)
    {
        IOptions<AttributionOptions> options = Options.Create(_options);

        var claimCodes = new ClaimCodeService(_store, _claimCodeGenerator, _clock, _metrics.Instruments, options);

        var loginKeys = new LoginKeyHasher(Options.Create(new CryptoOptions
        {
            MasterSecret = "unit-test-master-secret-for-login-keys-0123456789",
        }));

        return new ResolveInstall(
            _store,
            _clicks,
            _clickIds,
            claimCodes,
            loginKeys,
            new IpHasher("unit-test-ip-hash-secret-0123456789"u8.ToArray(), TimeSpan.FromHours(24)),
            _metrics.Instruments,
            clock ?? _clock,
            options,
            NullLogger<ResolveInstall>.Instance);
    }

    private static AttributedLink Link() => new(
        77,
        Tenant,
        "/summer",
        "summer-2026",
        "Summer sale",
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)));

    private static string Referrer(string clickId) =>
        "utm_source=google-play&utm_medium=cpc&" + InstallReferrerParser.ClickIdKey + "=" + clickId;

    private string AddClaimCode(string clickId, long? linkId = null)
    {
        ClaimCodeCredential credential = _claimCodeGenerator.Create();
        _store.AddClaimCode(new ClaimCodeRecord
        {
            TenantId = Tenant,
            CodeHash = credential.Hash,
            ClickId = clickId,
            LinkId = linkId,
            ExpiresAt = Now.AddMinutes(30),
            CreatedAt = Now,
        });

        return credential.Code;
    }

    private static ClickRecord Click(string clickId, DateTimeOffset occurredAt, string deeplinkPath = "/summer") => new()
    {
        Id = Guid.NewGuid(),
        OccurredAt = occurredAt,
        TenantId = Tenant,
        LinkId = 77,
        ClickId = clickId,
        DeeplinkPath = deeplinkPath,
    };

    private static DeviceSignalsDto Signals() => new()
    {
        Language = "en",
        Screen = "1170x2532@3",
        TzOffset = 120,
        DeviceModel = "iPhone15,2",
    };

    private static ConsentDto Consented() => new() { Analytics = true, Attribution = true, Ts = Now };

    private static ResolveRequestDto Request(
        string installId = "install-A",
        string platform = "android",
        string? osVersion = "14",
        string? referrer = null,
        string? claimCode = null,
        string? loginKey = null,
        DeviceSignalsDto? signals = null,
        ConsentDto? consent = null,
        bool withoutConsentSignal = false) => new()
        {
            InstallId = installId,
            Platform = platform,
            AppVersion = "1.0.0",
            OsVersion = osVersion,
            Referrer = referrer,
            ClaimCode = claimCode,
            LoginKey = loginKey,
            Signals = signals,

            // A caller that sends no consent object at all is a distinct case from one that sends
            // "attribution: false", and both have to be tested, so the default cannot swallow null.
            Consent = withoutConsentSignal ? null : consent ?? Consented(),
        };

    /// <summary>The answer without a match and without a trace of one. It is not final, because the user can agree later.</summary>
    private static void AssertNoMatch(ResolveResponseDto answer)
    {
        Assert.False(answer.Matched);
        Assert.Equal(MatchTypeNames.None, answer.MatchType);
        Assert.Equal(0m, answer.Confidence);
        Assert.Null(answer.ClickId);
        Assert.Null(answer.Link);
        Assert.Empty(answer.Params);
        Assert.True(answer.ExpiresIn > 0, "the answer must not be final");
    }

    private static Dictionary<string, string> EvidenceOf(AttributionRecord record)
    {
        Dictionary<string, string>? values =
            JsonSerializer.Deserialize<Dictionary<string, string>>(record.Evidence);

        Assert.NotNull(values);

        return values;
    }

    /// <summary>A clock on which each wait ends immediately. It remembers how long the waits were.</summary>
    private sealed class ImpatientClock : TimeProvider
    {
        internal TimeSpan Waited { get; private set; }

        public override DateTimeOffset GetUtcNow() => Now + Waited;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waited += dueTime;
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
