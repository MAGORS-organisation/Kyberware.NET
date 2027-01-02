using System.Collections.ObjectModel;
using System.Text.Json;

using Kyberware.Control.Features.Attribution;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The consent mode <c>off</c> stores no identifier, and an SDK event always has one: the <c>install_id</c>. The other
/// modes store the event, except when a text of it cannot be stored, and an open must not tell which slugs exist.
/// </summary>
public sealed class RecordEventsConsentTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly SdkCaller Caller = new(
        Tenant,
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Guid.Parse("33333333-3333-3333-3333-333333333333"));

    private readonly FakeAttributionStore _store = new();
    private readonly CapturingEventWriter _writer = new();
    private readonly ObservedAttributionMetrics _metrics = new();

    // 60 / 30 = 2 unknown slugs for each network and minute.
    private readonly AttributionRateLimiters _limiters = new(
        Options.Create(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 60 }));

    public void Dispose()
    {
        _limiters.Dispose();
        _metrics.Dispose();
    }

    [Fact]
    public async Task Record_WhenTheTenantIsOff_StoresNothingAndRefusesEachEvent()
    {
        _store.TenantConsentMode = ConsentMode.Off;
        AddLink(77, "open", domain: null);

        EventBatchOutcome outcome = await RecordAsync(Open("open"), new EventDto { Type = "session" });

        Assert.Equal(new EventBatchOutcome(Accepted: 0, Rejected: 2, DirectOpenAttributed: false), outcome);
        AssertNothingIsStored();
        Assert.Equal(["kyberware.attribution.rejected:consent_off"], _metrics.Outcomes);
    }

    [Theory]
    [InlineData(ConsentMode.AggregateOnly, null)]
    [InlineData(ConsentMode.Full, null)]
    [InlineData(ConsentMode.Full, ConsentMode.AggregateOnly)]
    public async Task Record_InTheOtherModes_StoresTheEventAndTheDirectOpen(ConsentMode tenant, ConsentMode? domain)
    {
        _store.TenantConsentMode = tenant;
        AddLink(77, "open", domain);

        EventBatchOutcome outcome = await RecordAsync(Open("open"));

        Assert.Equal(new EventBatchOutcome(Accepted: 1, Rejected: 0, DirectOpenAttributed: true), outcome);
        Assert.Equal(77, Assert.Single(_writer.Events).LinkId);
        Assert.Single(_store.Installs);
        Assert.Single(_store.OutboxEvents);
    }

    /// <summary>
    /// The other events of the batch do not belong to the domain, so the mode of the tenant decides about them. The
    /// operating system opens the app without asking the edge, so an open of an expired link is normal, and it does not
    /// change the mode of the domain.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Record_AnOpenOnADomainThatIsOff_IsRefusedAndTheRestIsStored(bool servable)
    {
        AddLink(77, "off", ConsentMode.Off, servable);

        EventBatchOutcome outcome = await RecordAsync(Open("off"), new EventDto { Type = "session" });

        Assert.Equal(new EventBatchOutcome(Accepted: 1, Rejected: 1, DirectOpenAttributed: false), outcome);
        SdkEvent stored = Assert.Single(_writer.Events);
        Assert.Equal(SdkEventType.Session, stored.Type);
        Assert.Null(stored.LinkId);
        Assert.Empty(_store.Attributions);
        Assert.Empty(_store.OutboxEvents);
    }

    /// <summary>
    /// The answer and the time of the answer are the same for each slug, because nobody looks the slug up.
    /// </summary>
    [Theory]
    [InlineData("off")]
    [InlineData("nothing-here")]
    public async Task Record_AnOpenOnADomainThatIsOff_IsRefusedWithoutALookUpOfTheSlug(string slug)
    {
        AddLink(77, "off", ConsentMode.Off);

        EventBatchOutcome outcome = await RecordAsync(Open(slug));

        Assert.Equal(new EventBatchOutcome(Accepted: 0, Rejected: 1, DirectOpenAttributed: false), outcome);
        Assert.Empty(_store.LookedUpHosts);
        AssertNothingIsStored();
    }

    /// <summary>A host of another tenant has no link of this tenant, so its links are not looked up either.</summary>
    [Fact]
    public async Task Record_AnOpenOnAHostOfSomebodyElse_IsStoredWithoutALookUpOfTheSlug()
    {
        EventBatchOutcome outcome = await RecordAsync(Open("open"));

        Assert.Equal(new EventBatchOutcome(Accepted: 1, Rejected: 0, DirectOpenAttributed: false), outcome);
        Assert.Null(Assert.Single(_writer.Events).LinkId);
        Assert.Empty(_store.LookedUpHosts);
    }

    /// <summary>PostgreSQL cannot store U+0000, and the write of a batch fails as a whole.</summary>
    [Fact]
    public async Task Record_AnEventWithTheCharacterZero_IsRefusedAndTheRestIsStored()
    {
        EventBatchOutcome outcome = await RecordAsync(
            new EventDto { Type = "custom", Name = "a\0b" },
            new EventDto { Type = "custom", Name = "level", Properties = new Dictionary<string, string> { ["world"] = "\0" } },
            new EventDto { Type = "custom", Name = "level", Properties = new Dictionary<string, string> { ["\0"] = "1" } },
            new EventDto { Type = "session" });

        Assert.Equal(new EventBatchOutcome(Accepted: 1, Rejected: 3, DirectOpenAttributed: false), outcome);
        Assert.Equal(SdkEventType.Session, Assert.Single(_writer.Events).Type);
    }

    /// <summary>An emoji has two UTF-16 code units, and PostgreSQL cannot store one of them alone.</summary>
    [Fact]
    public async Task Record_ANameThatIsTooLong_IsNotCutInTheMiddleOfACharacter()
    {
        _ = await RecordAsync(
            new EventDto { Type = "custom", Name = new string('a', 127) + "\U0001F600" },
            new EventDto { Type = "custom", Name = new string('b', 126) + "\U0001F600c" });

        Assert.Equal([new string('a', 127), new string('b', 126) + "\U0001F600"], _writer.Events.Select(static stored => stored.Name));
    }

    /// <summary>
    /// <c>/v1/resolve</c> can tell the match that an open made. So the third slug of this network makes none, although it
    /// exists. The event keeps its link, because no answer tells it.
    /// </summary>
    [Fact]
    public async Task Record_AfterTooManyUnknownSlugs_StoresTheOpensWithTheirLink_AndMakesNoMatch()
    {
        AddLink(77, "open", domain: null);

        EventBatchOutcome outcome = await RecordFromAsync("a", Open("guess-1"), Open("guess-1"), Open("guess-2"), Open("open"), Open("guess-3"));

        Assert.Equal(new EventBatchOutcome(Accepted: 5, Rejected: 0, DirectOpenAttributed: false), outcome);
        Assert.Equal([null, null, null, 77L, null], _writer.Events.Select(static stored => stored.LinkId));
        Assert.Equal([null, null, null, "https://go.example.com/open", null], _writer.Events.Select(static stored => stored.Url));
        Assert.Empty(_store.Attributions);
        Assert.Empty(_store.OutboxEvents);
        Assert.Equal(["kyberware.attribution.rejected:network_rate_limited"], _metrics.Outcomes);

        // It is the budget of /v1/resolve-link, it is over for the next batch too, and another network has its own.
        Assert.True(await _limiters.IsSlugGuessingBlockedAsync("a", TestContext.Current.CancellationToken));
        Assert.False((await RecordFromAsync("a", Open("open"))).DirectOpenAttributed);
        Assert.True((await RecordFromAsync("b", Open("open"))).DirectOpenAttributed);
    }

    /// <summary>The budget is asked for after the look-up, so batches that arrive together find no more than batches one after the other.</summary>
    [Fact]
    public async Task Record_WhenOtherBatchesSpendTheBudgetDuringTheLookUp_MakesNoMatch()
    {
        AddLink(77, "open", domain: null);
        _store.DuringLookUp = async () =>
        {
            Assert.True(await _limiters.MayTellAsync("a", new("go.example.com", "guess-1"), found: null, Tenant, TestContext.Current.CancellationToken));
            Assert.True(await _limiters.MayTellAsync("a", new("go.example.com", "guess-2"), found: null, Tenant, TestContext.Current.CancellationToken));
        };

        EventBatchOutcome outcome = await RecordFromAsync("a", Open("open"));

        Assert.Equal(new EventBatchOutcome(Accepted: 1, Rejected: 0, DirectOpenAttributed: false), outcome);
        Assert.Equal(77L, Assert.Single(_writer.Events).LinkId);
        Assert.Empty(_store.Attributions);
        Assert.Equal(["kyberware.attribution.rejected:network_rate_limited"], _metrics.Outcomes);
    }

    /// <summary>An open before the budget is spent makes the match, also when later opens of the batch are guesses.</summary>
    [Fact]
    public async Task Record_AnOpenBeforeTheBudgetIsSpent_MakesTheMatch()
    {
        AddLink(77, "open", domain: null);
        AddLink(78, "second", domain: null);

        EventBatchOutcome outcome = await RecordFromAsync("a", Open("guess-1"), Open("open"), Open("guess-2"), Open("guess-3"), Open("second"), Open("open"));

        Assert.Equal(new EventBatchOutcome(Accepted: 6, Rejected: 0, DirectOpenAttributed: true), outcome);
        Assert.Equal([null, 77L, null, null, 78L, 77L], _writer.Events.Select(static stored => stored.LinkId));
        Assert.Equal(77L, Assert.Single(_store.Attributions).LinkId);
    }

    /// <summary>Many people of one network can tap the same deleted link, and the opens of the good links still make a match.</summary>
    [Fact]
    public async Task Record_TheSameUnknownSlugInManyBatches_CostsTheNetworkOneSlug()
    {
        AddLink(77, "open", domain: null);

        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(new EventBatchOutcome(Accepted: 1, Rejected: 0, DirectOpenAttributed: false), await RecordFromAsync("a", Open("deleted")));
        }

        Assert.True((await RecordFromAsync("a", Open("open"))).DirectOpenAttributed);
        Assert.Empty(_metrics.Outcomes);
    }

    [Fact]
    public async Task Record_WhenTheOperatorSwitchedTheLimitOff_LooksEachSlugUp()
    {
        AddLink(77, "open", domain: null);
        using var noLimit = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 0 }));

        EventBatchOutcome outcome = await RecordFromAsync("a", noLimit, [.. Enumerable.Range(0, 50).Select(i => Open($"guess-{i}")), Open("open")]);

        Assert.Equal(new EventBatchOutcome(Accepted: 51, Rejected: 0, DirectOpenAttributed: true), outcome);
        Assert.Equal(51, _store.LookedUpHosts.Count);
    }

    /// <summary>These opens say nothing about a slug that somebody could guess, so they cost the network nothing.</summary>
    [Fact]
    public async Task Record_AForeignHost_AndASwitchedOffDomain_AreNoGuess()
    {
        AddLink(77, "open", domain: null);
        _store.Domains[(Tenant, "off.example.com")] = new OwnDomain(ConsentMode: null, IsActive: false);

        EventBatchOutcome outcome = await RecordFromAsync(
            "a",
            [
                .. Enumerable.Range(0, 5).Select(static i => new EventDto { Type = "link_open", Url = $"https://somebody-else.example.com/slug-{i}" }),
                .. Enumerable.Range(0, 5).Select(static i => new EventDto { Type = "link_open", Url = $"https://off.example.com/slug-{i}" }),
                Open("open"),
            ]);

        Assert.Equal(new EventBatchOutcome(Accepted: 11, Rejected: 0, DirectOpenAttributed: true), outcome);
        Assert.False(await _limiters.IsSlugGuessingBlockedAsync("a", TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The calls of <c>/v1/resolve-link</c> show whether the budget is spent. So a link that nobody can open costs as much as a slug
    /// without a link, also when it is on the host by mistake and belongs to another tenant.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Record_ALinkThatTheClientMustNotKnow_IsAGuess(bool ofAnotherTenant)
    {
        AddLink(78, "hidden", domain: null, servable: ofAnotherTenant, tenant: ofAnotherTenant ? Guid.Parse("99999999-9999-9999-9999-999999999999") : Tenant);
        _store.Domains[(Tenant, "go.example.com")] = new OwnDomain(ConsentMode: null, IsActive: true);

        _ = await RecordFromAsync("a", Open("hidden"), Open("guess-1"));

        Assert.Null(_writer.Events[0].LinkId);
        Assert.True(await _limiters.IsSlugGuessingBlockedAsync("a", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ConsentMode.AggregateOnly)]
    public async Task Record_AnOpenOfALinkThatIsNotServable_IsStoredWithoutTheLink(ConsentMode? domain)
    {
        AddLink(77, "expired", domain, servable: false);

        EventBatchOutcome outcome = await RecordAsync(Open("expired"));

        Assert.Equal(new EventBatchOutcome(Accepted: 1, Rejected: 0, DirectOpenAttributed: false), outcome);
        SdkEvent stored = Assert.Single(_writer.Events);
        Assert.Null(stored.LinkId);
        Assert.Null(stored.Url);
        Assert.Empty(_store.Attributions);
    }

    /// <summary>
    /// An SDK sends an open some seconds later together with the next events, and after an offline period much later. The reports count
    /// the conversions from the time of the attribution. With the time of the request, each conversion of the batch would be too old.
    /// </summary>
    /// <param name="opened">When the device opened the link, in seconds from now, or <see langword="null"/> for an event without a time.</param>
    /// <param name="matched">The time of the attribution, in seconds from now. The clock of a device can be fast.</param>
    [Theory]
    [InlineData(-3, -3)]
    [InlineData(-86_400, -86_400)]
    [InlineData(null, 0)]
    [InlineData(120, 0)]
    public async Task Record_ADirectOpen_HasTheTimeOfItsEvent(int? opened, int matched)
    {
        AddLink(77, "open", domain: null);
        AddLink(78, "second", domain: null);
        EventDto first = Open("open") with { Ts = opened is { } seconds ? Now.AddSeconds(seconds) : null };

        Assert.True((await RecordAsync(first, Open("second") with { Ts = Now.AddSeconds(-1) })).DirectOpenAttributed);

        AttributionRecord stored = Assert.Single(_store.Attributions);
        Assert.Equal((77L, Now.AddSeconds(matched)), (stored.LinkId, stored.MatchedAt));

        // The event of the webhook is this open.
        using JsonDocument payload = JsonDocument.Parse(Assert.Single(_store.OutboxEvents).PayloadJson);
        Assert.Equal(Now.AddSeconds(matched), payload.RootElement.GetProperty("occurred_at").GetDateTimeOffset());
    }

    [Theory]
    [InlineData("link_open")]
    [InlineData("no_such_type")]
    public async Task Record_ABatchWithoutAUsableEvent_LeavesNoInstallation(string type)
    {
        AddLink(77, "off", ConsentMode.Off);

        EventBatchOutcome outcome = await RecordAsync(Open("off") with { Type = type });

        Assert.Equal(new EventBatchOutcome(Accepted: 0, Rejected: 1, DirectOpenAttributed: false), outcome);
        AssertNothingIsStored();
    }

    private void AssertNothingIsStored()
    {
        Assert.Empty(_writer.Events);
        Assert.Empty(_store.Installs);
        Assert.Empty(_store.Attributions);
        Assert.Empty(_store.OutboxEvents);
    }

    private Task<EventBatchOutcome> RecordAsync(params EventDto[] events) => RecordFromAsync("network", events);

    private Task<EventBatchOutcome> RecordFromAsync(string network, params EventDto[] events) => RecordFromAsync(network, _limiters, events);

    private Task<EventBatchOutcome> RecordFromAsync(string network, AttributionRateLimiters limiters, EventDto[] events) =>
        new RecordEvents(
            _store,
            _writer,
            limiters,
            _metrics.Instruments,
            new ControlTestClock(Now),
            Options.Create(new AttributionOptions()),
            NullLogger<RecordEvents>.Instance).ExecuteAsync(
                new EventBatchDto { InstallId = "install-1", Platform = "ios", Events = events },
                Caller,
                network,
                TestContext.Current.CancellationToken);

    private void AddLink(long id, string slug, ConsentMode? domain, bool servable = true, Guid? tenant = null) => _store.AddLink(
        new AttributedLink(
            id,
            tenant ?? Tenant,
            "/open",
            Campaign: null,
            Title: null,
            ReadOnlyDictionary<string, string>.Empty,
            IsServable: servable,
            DomainConsentMode: domain),
        host: "go.example.com",
        slug);

    private static EventDto Open(string slug) => new() { Type = "link_open", Url = "https://go.example.com/" + slug };

    private sealed class CapturingEventWriter : ISdkEventWriter
    {
        internal List<SdkEvent> Events { get; } = [];

        public Task WriteBatchAsync(IReadOnlyList<SdkEvent> batch, CancellationToken ct)
        {
            Events.AddRange(batch);
            return Task.CompletedTask;
        }
    }
}
