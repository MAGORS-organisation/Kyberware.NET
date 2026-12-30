using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Identity;
using Kyberware.Crypto;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;
using Kyberware.Persistence.Fast.Attribution;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Npgsql;
using NSubstitute;
using StackExchange.Redis;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Covers <c>POST /v1/login-hints</c>, <c>ILoginHintStore</c> <c>O(1)</c> indexed S2
/// lookup inside <see cref="ResolveInstall"/>, Valkey write-through cache hits in
/// <see cref="DapperLoginHintStore"/>, consent gating, and tenant isolation.
/// </summary>
public sealed class LoginHintTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly Guid AppA = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly SdkCaller CallerA = new(TenantA, AppA, Guid.Parse("33333333-3333-3333-3333-333333333333"));

    private readonly FakeAttributionStore _store = new();
    private readonly FakeClickLookup _clicks = new();
    private readonly InMemoryLoginHintStore _hints = new();
    private readonly AttributionMetrics _metrics = new(meterFactory: null);
    private readonly ControlTestClock _clock = new(Now);
    private readonly ClickIdCodec _clickIds = new(
        "unit-test-click-id-permutation-key!"u8.ToArray(),
        "unit-test-click-id-mac-key-000000!!"u8.ToArray());

    private readonly ClaimCodeGenerator _claimCodeGenerator = new("unit-test-claim-code-secret-0123456"u8.ToArray());
    private readonly LoginKeyHasher _loginKeys = new(Options.Create(new CryptoOptions
    {
        MasterSecret = "unit-test-master-secret-0123456789abcdef",
    }));

    private readonly IpHasher _ipHasher = new("unit-test-ip-hash-secret-0123456789!!"u8.ToArray(), TimeSpan.FromDays(1));
    private readonly AttributionOptions _options = new();

    public void Dispose() => _metrics.Dispose();

    [Fact]
    public async Task TryLoginAsync_UsesIndexedHintStoreWithoutScanningClickStream()
    {
        _store.AddLink(new AttributedLink(
            Id: 42,
            TenantId: TenantA,
            DeeplinkPath: "/account/welcome",
            Campaign: "q3-login",
            Title: "Welcome",
            Parameters: new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["utm_source"] = "newsletter",
            })));

        string clickId = _clickIds.New(Now.AddMinutes(-5));
        byte[] loginHash = _loginKeys.Hash("user-alice@example.com");

        await _hints.RecordAsync(
            new ClickLoginHint
            {
                Id = Guid.NewGuid(),
                TenantId = TenantA,
                LoginKeyHash = loginHash,
                ClickId = clickId,
                LinkId = 42,
                DeeplinkPath = "/promo/vip",
                OccurredAt = Now.AddMinutes(-5),
                ExpiresAt = Now.AddHours(24),
            },
            CancellationToken.None);

        var scanFailClicks = new FailOnCandidateScanClickLookup();
        ResolveInstall engine = CreateEngine(scanFailClicks, _hints);

        ResolveOutcome outcome = await engine.ExecuteAsync(
            new ResolveRequestDto
            {
                InstallId = "inst-o1-login-0001",
                Platform = "ios",
                LoginKey = "user-alice@example.com",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            IPAddress.Parse("203.0.113.10"),
            CancellationToken.None);

        Assert.Null(outcome.ClaimCodeError);
        Assert.NotNull(outcome.Response);
        Assert.True(outcome.Response.Matched);
        Assert.Equal("login", outcome.Response.MatchType);
        Assert.Equal(clickId, outcome.Response.ClickId);
        Assert.Equal("42", outcome.Response.Link?.Id);
        Assert.Equal("/promo/vip", outcome.Response.Link?.DeeplinkPath);
        Assert.Equal("newsletter", outcome.Response.Params["utm_source"]);
    }

    /// <summary>
    /// The click is often not stored yet when the hint comes, and the URL of the hint then names the link. The stored
    /// click can belong to another link, or to another tenant.
    /// </summary>
    [Theory]
    [InlineData(null, false, true)]
    [InlineData(ConsentMode.AggregateOnly, false, false)]
    [InlineData(null, true, false)]
    public async Task TryLoginAsync_FollowsTheStoredClickAndNotTheUrlOfTheHint(
        ConsentMode? clickedDomain,
        bool clickOfAnotherTenant,
        bool matches)
    {
        AddLink(77, "/clicked", clickedDomain);
        AddLink(88, "/named", matches ? ConsentMode.AggregateOnly : null);
        DateTimeOffset clickedAt = Now.AddMinutes(-5);
        string clickId = _clickIds.New(clickedAt);
        await _hints.RecordAsync(
            new ClickLoginHint
            {
                Id = Guid.NewGuid(),
                TenantId = TenantA,
                LoginKeyHash = _loginKeys.Hash("buyer-77"),
                ClickId = clickId,
                LinkId = 88,
                DeeplinkPath = "/named",
                OccurredAt = clickedAt,
                ExpiresAt = Now.AddHours(24),
            },
            CancellationToken.None);
        _clicks.Add(new ClickRecord
        {
            Id = Guid.NewGuid(),
            OccurredAt = clickedAt,
            TenantId = clickOfAnotherTenant ? TenantB : TenantA,
            LinkId = 77,
            ClickId = clickId,
        });

        ResolveOutcome outcome = await CreateEngine(_clicks, _hints).ExecuteAsync(
            new ResolveRequestDto
            {
                InstallId = "inst-stored-click-01",
                Platform = "ios",
                LoginKey = "buyer-77",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            IPAddress.Parse("203.0.113.13"),
            CancellationToken.None);

        Assert.Equal(matches, outcome.Response!.Matched);
        Assert.Equal(matches ? "77" : null, outcome.Response.Link?.Id);
        Assert.Equal(matches ? "/clicked" : null, outcome.Response.Link?.DeeplinkPath);
        Assert.Equal(matches ? clickId : null, Assert.Single(_store.Attributions).ClickId);

        void AddLink(long id, string path, ConsentMode? domain) => _store.AddLink(new AttributedLink(
            id,
            TenantA,
            path,
            Campaign: null,
            Title: null,
            ReadOnlyDictionary<string, string>.Empty,
            DomainConsentMode: domain));
    }

    [Fact]
    public async Task TryLoginAsync_DoesNotScanClickStreamCandidates_WhenNoHintExists()
    {
        _store.AddLink(new AttributedLink(
            Id: 77,
            TenantId: TenantA,
            DeeplinkPath: "/legacy/home",
            Campaign: "legacy",
            Title: "Legacy",
            Parameters: ReadOnlyDictionary<string, string>.Empty));

        string clickId = _clickIds.New(Now.AddMinutes(-10));
        byte[] loginHash = _loginKeys.Hash("legacy-user");
        _clicks.Add(new ClickRecord
        {
            Id = Guid.NewGuid(),
            OccurredAt = Now.AddMinutes(-10),
            TenantId = TenantA,
            LinkId = 77,
            ClickId = clickId,
            DeeplinkPath = "/legacy/home",
            Extra = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["login_key"] = Convert.ToHexStringLower(loginHash),
            }),
        });

        ResolveInstall engine = CreateEngine(new FailOnCandidateScanClickLookup(), _hints);

        ResolveOutcome outcome = await engine.ExecuteAsync(
            new ResolveRequestDto
            {
                InstallId = "inst-fallback-login-01",
                Platform = "android",
                LoginKey = "legacy-user",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            IPAddress.Parse("203.0.113.11"),
            CancellationToken.None);

        Assert.NotNull(outcome.Response);
        Assert.False(outcome.Response.Matched);
        Assert.Equal("none", outcome.Response.MatchType);
    }

    [Fact]
    public async Task PostLoginHints_DeclinesStorage_WhenDomainConsentOverrideRestrictsLink()
    {
        _store.AddLink(
            new AttributedLink(
                Id: 89,
                TenantId: TenantA,
                DeeplinkPath: "/restricted",
                Campaign: "privacy",
                Title: "Restricted",
                Parameters: ReadOnlyDictionary<string, string>.Empty,
                DomainConsentMode: ConsentMode.AggregateOnly),
            host: "eu.example.sk",
            slug: "offer");

        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, LoginHintResponseDto? response) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "eu-user",
                Url = "https://eu.example.sk/offer",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.NotNull(response);
        Assert.False(response.Accepted);
        Assert.Null(response.ExpiresAt);
        Assert.Empty(_hints.Recorded);
    }

    [Fact]
    public async Task PostLoginHints_FallsBackToUrl_WhenClickIdIsInvalidOrExpiredAndUrlIsPresent()
    {
        _store.AddLink(
            new AttributedLink(
                Id: 90,
                TenantId: TenantA,
                DeeplinkPath: "/fallback",
                Campaign: "web",
                Title: "Fallback",
                Parameters: ReadOnlyDictionary<string, string>.Empty),
            host: "go.example.sk",
            slug: "save");

        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, LoginHintResponseDto? response) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "web-buyer",
                ClickId = "not-a-valid-click-id",
                Url = "https://go.example.sk/save",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.NotNull(response);
        Assert.True(response.Accepted);
        ClickLoginHint stored = Assert.Single(_hints.Recorded);
        Assert.Equal(90, stored.LinkId);
        Assert.StartsWith("lh_", stored.ClickId, StringComparison.Ordinal);
    }

    /// <summary>
    /// The answers 404 and 202 tell whether a slug exists. So this route has the budget of <c>/v1/resolve-link</c>, and when it is
    /// spent, each slug gets 429.
    /// </summary>
    [Fact]
    public async Task PostLoginHints_UnknownSlugs_TakeThePlacesOfResolveLink_AndThenEachSlugIsRefused()
    {
        AddLink(91, "campaign", servable: true);
        AddLink(92, "ended", servable: false);
        int[] accepted = [StatusCodes.Status202Accepted, StatusCodes.Status202Accepted];

        // 90 / 30 = 3 unknown slugs.
        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 90 }));

        Assert.Equal(accepted, await NameAsync("campaign", "campaign"));
        Assert.Equal([404, 404, 404], await NameAsync("ended", "ended", "guess-1"));
        Assert.Equal(accepted, await NameAsync("campaign", "campaign"));
        Assert.Equal([404, 429, 429, 429], await NameAsync("guess-2", "guess-3", "ended", "campaign"));
        Assert.True(await limiters.IsSlugGuessingBlockedAsync(limiters.KeyOf(TenantA, IPAddress.Parse("203.0.113.50")), CancellationToken.None));
        Assert.Equal(4, _hints.Recorded.Count);

        // A host of somebody else has the same answer for each slug, and a click identifier names no slug.
        using var others = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 30 }));
        Assert.Equal((404, null), await InvokeRecordLoginHintAsync(Hint("https://somebody-else.example.com/a"), CallerA, others));
        Assert.Equal((404, null), await InvokeRecordLoginHintAsync(Hint("https://somebody-else.example.com/b"), CallerA, others));
        Assert.Equal((404, null), await InvokeRecordLoginHintAsync(Hint("https://go.example.sk/guess"), CallerA, others));
        Assert.Equal((429, null), await InvokeRecordLoginHintAsync(Hint("https://go.example.sk/campaign"), CallerA, others));
        Assert.Equal(202, (await InvokeRecordLoginHintAsync(Hint(url: null) with { ClickId = _clickIds.New(Now.AddMinutes(-1)) }, CallerA, others)).StatusCode);

        async Task<List<int>> NameAsync(params string[] slugs)
        {
            List<int> answers = [];

            foreach (string slug in slugs)
            {
                answers.Add((await InvokeRecordLoginHintAsync(Hint("https://go.example.sk/" + slug), CallerA, limiters)).StatusCode);
            }

            return answers;
        }

        static LoginHintRequestDto Hint(string? url) => new()
        {
            LoginKey = "web-buyer",
            Url = url,
            Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
        };

        void AddLink(long id, string slug, bool servable) => _store.AddLink(
            new AttributedLink(id, TenantA, "/x", Campaign: null, Title: null, ReadOnlyDictionary<string, string>.Empty, IsServable: servable),
            host: "go.example.sk",
            slug);
    }

    /// <summary>Hints that arrive together all pass the question before the look-up.</summary>
    [Fact]
    public async Task PostLoginHints_WhenOthersSpendTheBudgetDuringTheLookUp_IsRefusedAlsoForASlugThatExists()
    {
        _store.AddLink(
            new AttributedLink(93, TenantA, "/x", Campaign: null, Title: null, ReadOnlyDictionary<string, string>.Empty),
            host: "go.example.sk",
            slug: "campaign");
        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 30 }));
        _store.DuringLookUp = async () => Assert.True(await limiters.MayTellAsync(
            limiters.KeyOf(TenantA, IPAddress.Parse("203.0.113.50")), new("go.example.sk", "guess"), found: null, TenantA, CancellationToken.None));

        (int statusCode, _) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "web-buyer",
                Url = "https://go.example.sk/campaign",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status429TooManyRequests, statusCode);
        Assert.Empty(_hints.Recorded);
    }

    [Theory]
    [InlineData("/of-the-link", "/of-the-link")]
    [InlineData(null, "/of-the-request")]
    public async Task PostLoginHints_TakesTheDeepLinkPathOfTheRequest_OnlyWhenTheLinkHasNone(string? ofTheLink, string stored)
    {
        // The OpenAPI document says it. A page that sends its own path must know that the one of the short link wins.
        _store.AddLink(
            new AttributedLink(
                Id: 91,
                TenantId: TenantA,
                DeeplinkPath: ofTheLink,
                Campaign: null,
                Title: null,
                Parameters: ReadOnlyDictionary<string, string>.Empty),
            host: "go.example.sk",
            slug: "path");

        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, _) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "web-buyer",
                Url = "https://go.example.sk/path",
                DeeplinkPath = "/of-the-request",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.Equal(stored, Assert.Single(_hints.Recorded).DeeplinkPath);
    }

    [Fact]
    public async Task PostLoginHints_DeclinesStorage_WhenAttributionConsentAbsent()
    {
        string clickId = _clickIds.New(Now.AddMinutes(-1));
        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, LoginHintResponseDto? response) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "alice@example.com",
                ClickId = clickId,
                Consent = new ConsentDto { Analytics = true, Attribution = false, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.NotNull(response);
        Assert.False(response.Accepted);
        Assert.Null(response.ExpiresAt);
        Assert.Empty(_hints.Recorded);
    }

    [Fact]
    public async Task PostLoginHints_DeclinesStorage_WhenClickIsNotStoredYetAndATenantDomainIsStricter()
    {
        // The click row is not in click_events yet and no url names the link, so its domain is
        // unknown. One domain of the tenant forbids the linkage, so the hint must not be stored.
        _store.AddDomainConsentOverride(TenantA, ConsentMode.AggregateOnly);
        string clickId = _clickIds.New(Now.AddMinutes(-1));
        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, LoginHintResponseDto? response) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "eu-user",
                ClickId = clickId,
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.NotNull(response);
        Assert.False(response.Accepted);
        Assert.Null(response.ExpiresAt);
        Assert.Empty(_hints.Recorded);
    }

    [Fact]
    public async Task PostLoginHints_DeclinesStorage_WhenTheClickedLinkIsGoneAndATenantDomainIsStricter()
    {
        // The click is stored, but its link has been quarantined or deleted since, so it is not found.
        _store.AddDomainConsentOverride(TenantA, ConsentMode.AggregateOnly);
        string clickId = _clickIds.New(Now.AddMinutes(-1));
        _clicks.Add(new ClickRecord
        {
            Id = Guid.NewGuid(),
            OccurredAt = Now.AddMinutes(-1),
            TenantId = TenantA,
            LinkId = 404,
            ClickId = clickId,
        });
        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, LoginHintResponseDto? response) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "eu-user",
                ClickId = clickId,
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.NotNull(response);
        Assert.False(response.Accepted);
        Assert.Null(response.ExpiresAt);
        Assert.Empty(_hints.Recorded);
    }

    [Fact]
    public async Task PostLoginHints_StoresHint_WhenClickIsNotStoredYetAndNoTenantDomainIsStricter()
    {
        // Another tenant's stricter domain must not change the answer for this tenant.
        _store.AddDomainConsentOverride(TenantB, ConsentMode.Off);
        string clickId = _clickIds.New(Now.AddMinutes(-1));
        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, LoginHintResponseDto? response) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "alice@example.com",
                ClickId = clickId,
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.NotNull(response);
        Assert.True(response.Accepted);
        ClickLoginHint hint = Assert.Single(_hints.Recorded);
        Assert.Equal(clickId, hint.ClickId);
        Assert.Null(hint.LinkId);
        Assert.Equal(Now.AddHours(_options.LoginWindowHours), response.ExpiresAt);
        Assert.Equal(hint.ExpiresAt, response.ExpiresAt);
    }

    [Fact]
    public async Task PostLoginHints_RejectsCrossTenantClick()
    {
        string foreignClickId = _clickIds.New(Now.AddMinutes(-2));
        _clicks.Add(new ClickRecord
        {
            Id = Guid.NewGuid(),
            OccurredAt = Now.AddMinutes(-2),
            TenantId = TenantB,
            LinkId = 9001,
            ClickId = foreignClickId,
        });

        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, _) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "attacker@example.com",
                ClickId = foreignClickId,
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status404NotFound, statusCode);
        Assert.Empty(_hints.Recorded);
    }

    [Fact]
    public async Task PostLoginHints_PersistsByUrlAndReconcilesS2Login()
    {
        _store.AddLink(
            new AttributedLink(
                Id: 88,
                TenantId: TenantA,
                DeeplinkPath: "/cart/recover",
                Campaign: "winback",
                Title: "Cart",
                Parameters: ReadOnlyDictionary<string, string>.Empty),
            host: "go.example.sk",
            slug: "cart20");

        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()));

        (int statusCode, LoginHintResponseDto? response) = await InvokeRecordLoginHintAsync(
            new LoginHintRequestDto
            {
                LoginKey = "buyer-99",
                Url = "https://go.example.sk/cart20",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            limiters);

        Assert.Equal(StatusCodes.Status202Accepted, statusCode);
        Assert.NotNull(response);
        Assert.True(response.Accepted);
        Assert.Single(_hints.Recorded);

        ResolveInstall engine = CreateEngine(new FailOnCandidateScanClickLookup(), _hints);
        ResolveOutcome outcome = await engine.ExecuteAsync(
            new ResolveRequestDto
            {
                InstallId = "inst-url-hint-01",
                Platform = "ios",
                LoginKey = "buyer-99",
                Consent = new ConsentDto { Analytics = true, Attribution = true, Ts = Now },
            },
            CallerA,
            IPAddress.Parse("203.0.113.12"),
            CancellationToken.None);

        Assert.NotNull(outcome.Response);
        Assert.True(outcome.Response.Matched);
        Assert.Equal("login", outcome.Response.MatchType);
        Assert.Equal("88", outcome.Response.Link?.Id);
        Assert.Equal("/cart/recover", outcome.Response.Link?.DeeplinkPath);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2012", Justification = "NSubstitute mock return setup.")]
    public async Task DapperLoginHintStore_ReturnsValkeyCachedHintWithoutTouchingDatabase()
    {
        byte[] hash = _loginKeys.Hash("cached-user");
        string expectedKey = $"kyberware:lhint:{TenantA:N}:{Convert.ToHexStringLower(hash)}";

        var cachedEntry = new LoginHintCacheEntry(
            Id: Guid.NewGuid(),
            ClickId: "ck_cached_1",
            LinkId: 123,
            DeeplinkPath: "/vip",
            OccurredAt: Now.AddMinutes(-2),
            ExpiresAt: Now.AddHours(1));

        string json = JsonSerializer.Serialize(cachedEntry, FastPersistenceJsonContext.Default.LoginHintCacheEntry);

        IDatabase redisDb = Substitute.For<IDatabase>();
        redisDb.HashGetAsync(Arg.Any<RedisKey>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(Task.FromResult(new[] { RedisValue.Null }));
        redisDb.HashGetAsync((RedisKey)expectedKey, Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(Task.FromResult(new[] { (RedisValue)json }));

        IConnectionMultiplexer redis = Substitute.For<IConnectionMultiplexer>();
        redis.IsConnected.Returns(true);
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(redisDb);

        await using NpgsqlDataSource unusedDb = new NpgsqlDataSourceBuilder("Host=127.0.0.1;Port=1;Database=unused").Build();
        var store = new DapperLoginHintStore(unusedDb, new FastPersistenceOptions(), redis);

        ClickLoginHint? result = await store.FindLatestAsync(
            TenantA,
            hash,
            Now.AddHours(-24),
            Now,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(cachedEntry.ClickId, result.ClickId);
        Assert.Equal(123, result.LinkId);
        Assert.Equal("/vip", result.DeeplinkPath);
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(TaskCanceledException))]
    [SuppressMessage("Reliability", "CA2012", Justification = "NSubstitute mock return setup.")]
    public async Task DapperLoginHintStore_AsksTheDatabase_WhenTheClientGivesUpTheConnectionToValkey(Type failure)
    {
        IDatabase redisDb = Substitute.For<IDatabase>();
        redisDb.HashGetAsync(Arg.Any<RedisKey>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(Task.FromException<RedisValue[]>((Exception)Activator.CreateInstance(failure)!));

        IConnectionMultiplexer redis = Substitute.For<IConnectionMultiplexer>();
        redis.IsConnected.Returns(true);
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(redisDb);

        await using NpgsqlDataSource unreachableDb = new NpgsqlDataSourceBuilder("Host=127.0.0.1;Port=1;Database=unused").Build();
        var store = new DapperLoginHintStore(unreachableDb, new FastPersistenceOptions(), redis);

        // Nothing listens on this port, so the exception of the database shows that the store went on.
        await Assert.ThrowsAsync<NpgsqlException>(async () => await store.FindLatestAsync(
            TenantA,
            _loginKeys.Hash("cached-user"),
            Now.AddHours(-24),
            Now,
            CancellationToken.None));
    }

    private ResolveInstall CreateEngine(IClickLookup clickLookup, ILoginHintStore? hintStore)
    {
        var opt = Options.Create(_options);
        var claimCodes = new ClaimCodeService(_store, _claimCodeGenerator, _clock, _metrics, opt);

        return new ResolveInstall(
            _store,
            clickLookup,
            _clickIds,
            claimCodes,
            _loginKeys,
            _ipHasher,
            _metrics,
            _clock,
            opt,
            NullLogger<ResolveInstall>.Instance,
            hintStore);
    }

    private async Task<(int StatusCode, LoginHintResponseDto? Body)> InvokeRecordLoginHintAsync(
        LoginHintRequestDto dto,
        SdkCaller caller,
        AttributionRateLimiters limiters)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        await using ServiceProvider sp = services.BuildServiceProvider();

        string payload = JsonSerializer.Serialize(dto, AttributionJsonContext.Default.LoginHintRequestDto);
        var context = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(KyberwareClaimTypes.TenantId, caller.TenantId.ToString()),
                    new Claim(KyberwareClaimTypes.AppId, caller.AppId.ToString()),
                    new Claim(KyberwareClaimTypes.ActorId, caller.SdkKeyId.ToString()),
                ],
                authenticationType: "kyberware-key")),
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.50");
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        context.Request.ContentType = "application/json";
        context.Response.Body = new MemoryStream();

        IResult result = await AttributionEndpointExtensions.RecordLoginHintAsync(
            context,
            _store,
            _clickIds,
            _clicks,
            _loginKeys,
            _hints,
            limiters,
            _metrics,
            _clock,
            new StaticOptionsMonitor<AttributionOptions>(_options),
            new StaticOptionsMonitor<AttributionRateLimitOptions>(new AttributionRateLimitOptions()),
            CancellationToken.None);

        await result.ExecuteAsync(context);
        context.Response.Body.Position = 0;

        if (context.Response.StatusCode == StatusCodes.Status202Accepted)
        {
            LoginHintResponseDto? parsed = await JsonSerializer.DeserializeAsync(
                context.Response.Body,
                AttributionJsonContext.Default.LoginHintResponseDto);
            return (context.Response.StatusCode, parsed);
        }

        return (context.Response.StatusCode, null);
    }

    private sealed class InMemoryLoginHintStore : ILoginHintStore
    {
        public List<ClickLoginHint> Recorded { get; } = [];

        public ValueTask RecordAsync(ClickLoginHint hint, CancellationToken ct)
        {
            Recorded.Add(hint);
            return ValueTask.CompletedTask;
        }

        public ValueTask<ClickLoginHint?> FindLatestAsync(
            Guid tenantId,
            byte[] loginKeyHash,
            DateTimeOffset minOccurredAt,
            DateTimeOffset now,
            CancellationToken ct)
        {
            ClickLoginHint? match = Recorded
                .Where(h =>
                    h.TenantId == tenantId &&
                    h.LoginKeyHash.AsSpan().SequenceEqual(loginKeyHash) &&
                    h.OccurredAt >= minOccurredAt &&
                    h.ExpiresAt > now)
                .OrderByDescending(h => h.OccurredAt)
                .FirstOrDefault();

            return ValueTask.FromResult(match);
        }
    }

    private sealed class FailOnCandidateScanClickLookup : IClickLookup
    {
        public ValueTask<ClickRecord?> FindByClickIdAsync(string clickId, DateTimeOffset hintFrom, DateTimeOffset hintTo, CancellationToken ct) =>
            ValueTask.FromResult<ClickRecord?>(null);

        public ValueTask<IReadOnlyList<ClickRecord>> FindCandidatesAsync(
            Guid tenantId,
            DateTimeOffset from,
            DateTimeOffset to,
            string? ipPrefix,
            string? osFamily,
            CancellationToken ct) =>
            throw new InvalidOperationException("FindCandidatesAsync should not be called when an indexed S2 login hint exists.");
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
