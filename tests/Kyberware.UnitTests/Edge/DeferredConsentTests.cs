using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Kyberware.Crypto;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Links;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
using Kyberware.Edge.Clients;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.RateLimiting;
using Kyberware.Edge.Rendering;
using Kyberware.Edge.Resolution;
using Kyberware.Edge.Telemetry;
using Kyberware.Persistence.Fast.Attribution;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Configuration;
using Kyberware.Persistence.Fast.Links;
using Kyberware.UnitTests.Crypto;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using NSubstitute;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// Verifies Step 5a (<c>click_events.extra["deeplink_path"]</c>) and Step 5b (the zero-JS deferred
/// attribution consent form on full-consent interstitials backed by <c>POST /_dl/consent</c>).
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2012:Use ValueTasks correctly",
    Justification = "NSubstitute records ValueTask returns in test setup.")]
public sealed partial class DeferredConsentTests : IAsyncLifetime
{
    private const string IosInstagramUserAgent =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/21F90 Instagram 330.0.0.0.1";

    private const string AndroidInstagramUserAgent =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Mobile Safari/537.36 Instagram 330.0.0.0.1";

    private static readonly DateTimeOffset Now = new(2026, 9, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly ClientClassifier SharedClassifier =
        new(NullGeoIpResolver.Instance, Options.Create(new EdgeOptions()));

    private readonly ServiceProvider _services;
    private readonly EdgeMetrics _metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());
    private readonly RecordingClickSink _sink = new();
    private readonly RecordingClaimCodeWriter _claimWriter = new();
    private readonly ILinkStore _links = Substitute.For<ILinkStore>();
    private readonly IDomainConfigStore _domains = Substitute.For<IDomainConfigStore>();
    private readonly IBotVerifier _botVerifier = Substitute.For<IBotVerifier>();
    private readonly NotFoundEnumerationGuard _guard;
    private readonly SignedTokenCodec _tokenCodec;
    private readonly LinkResolver _resolver;

    public DeferredConsentTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHybridCache();
        _services = services.BuildServiceProvider();

        var clock = new EdgeTestClock(Now) { TimerSpeed = 20 };

        _guard = new NotFoundEnumerationGuard(
            Options.Create(new EdgeRateLimitOptions()),
            clock,
            _metrics,
            NullLogger<NotFoundEnumerationGuard>.Instance);

        var cryptoOptions = new CryptoOptions
        {
            MasterSecret = CryptoTestKeys.MasterSecret,
            SigningAlgorithm = SignatureAlgorithms.Ed25519,
        };

        SigningKeyMaterial key = SigningKeyFactory.Generate(
            SignatureAlgorithms.Ed25519,
            SigningKeyPurposes.Token,
            notBefore: Now.AddDays(-1),
            notAfter: Now.AddDays(30));

        _tokenCodec = new SignedTokenCodec(
            new StaticKeyRing(key, clock),
            new InMemoryTokenReplayGuard(cryptoOptions.ReplayGuardCapacity, clock, NullLogger<InMemoryTokenReplayGuard>.Instance),
            Options.Create(cryptoOptions),
            clock);

        _resolver = new LinkResolver(
            _services.GetRequiredService<HybridCache>(),
            _links,
            _domains,
            SharedClassifier,
            _botVerifier,
            new RoutingEngine(clock),
            _sink,
            new StubClickIdCodec(),
            new IpHasher("unit-test-ip-hash-secret-0123456789"u8.ToArray(), TimeSpan.FromHours(24)),
            _guard,
            _metrics,
            new EdgeCacheOptions(),
            Options.Create(new EdgeOptions()),
            Options.Create(new EdgePrivacyOptions { IpStorage = IpStorageModes.Full }),
            Options.Create(new InterstitialOptions()),
            Options.Create(new EdgeClaimCodeOptions()),
            clock,
            NullLogger<LinkResolver>.Instance,
            new ClaimCodeGenerator("unit-test-claim-secret-0123456789abcdef"u8),
            _claimWriter,
            _tokenCodec);

        _domains.GetDomainAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<DomainRuntimeConfig?>(null));
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _guard.Dispose();
        _metrics.Dispose();
        await _services.DisposeAsync();
    }

    [Theory]
    [InlineData(ConsentMode.Full, "link-full", true)]
    [InlineData(ConsentMode.AggregateOnly, "link-aggregateonly", true)]
    [InlineData(ConsentMode.Off, "link-off", false)]
    public async Task Resolve_RecordsDeeplinkPathInClickEventExtra_UnlessConsentOff(
        ConsentMode mode,
        string slug,
        bool expectedStored)
    {
        GivenStoreInterstitialLink("go.example", slug, mode, "/product/42");

        _ = await ResolveAsync("go.example", slug, AndroidInstagramUserAgent);

        ClickEvent recorded = Assert.Single(_sink.Events);
        if (expectedStored)
        {
            Assert.NotNull(recorded.Extra);
            Assert.Equal("/product/42", recorded.Extra[DapperClickLookup.DeeplinkPathKey]);
        }
        else
        {
            Assert.Null(recorded.Extra);
        }
    }

    /// <summary>Without a link there is no tenant, so no consent mode allows any data about the visitor.</summary>
    [Fact]
    public async Task Resolve_AShortLinkThatIsNotFound_RecordsNoDataAboutTheVisitor()
    {
        _ = await ResolveAsync("go.example", "unknown", AndroidInstagramUserAgent);

        ClickEvent recorded = Assert.Single(_sink.Events);
        Assert.Equal(DecisionNames.NotFound, recorded.Decision);
        Assert.Equal("off", recorded.ConsentMode);
        Assert.Equal(string.Empty, recorded.ClickId);
        Assert.All(
            new[]
            {
                recorded.IpHash as object,
                recorded.IpPrefix,
                recorded.UaFamily,
                recorded.OsFamily,
                recorded.OsVersion,
                recorded.DeviceClass,
                recorded.Country,
                recorded.Region,
                recorded.Language,
                recorded.ReferrerHost,
            },
            Assert.Null);
    }

    [Fact]
    public async Task Resolve_And_PostConsent_AndroidInterstitial_UnlocksPlayStoreClickIdAndConsumesToken()
    {
        GivenStoreInterstitialLink("go.example", "android-offer", ConsentMode.Full, "/offer/android");

        // 1. Initial GET without consent emits zero-JS opt-in form and strips dl_cid from store URL.
        RenderedPage initial = await ResolveAsync("go.example", "android-offer", AndroidInstagramUserAgent);

        Assert.Equal(StatusCodes.Status200OK, initial.Status);
        Assert.Contains("form-action 'self';", initial.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.Contains("action=\"/_dl/consent\"", initial.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("dl_cid", initial.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-kyberware-delay", initial.Html, StringComparison.Ordinal);

        string token = ExtractHiddenToken(initial.Html);

        // 2. Submitting the form unlocks dl_cid on Play Store URL, restores form-action 'none', and logs Full click.
        RenderedPage consented = await PostConsentAsync("go.example", token, AndroidInstagramUserAgent);

        Assert.Equal(StatusCodes.Status200OK, consented.Status);
        Assert.Contains("form-action 'none';", consented.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("action=\"/_dl/consent\"", consented.Html, StringComparison.Ordinal);
        Assert.Contains("play.google.com", consented.Html, StringComparison.Ordinal);
        Assert.Contains("dl_cid", consented.Html, StringComparison.Ordinal);

        Assert.Equal(2, _sink.Events.Count);
        Assert.Null(_sink.Events[0].IpPrefix);
        Assert.Equal("full", _sink.Events[1].ConsentMode);
        Assert.Equal("203.0.113.0/24", _sink.Events[1].IpPrefix);
        Assert.NotEqual(_sink.Events[0].ClickId, _sink.Events[1].ClickId);
        Assert.Equal("/offer/android", _sink.Events[1].Extra![DapperClickLookup.DeeplinkPathKey]);

        // 3. Replaying the same single-use token is rejected with 404.
        RenderedPage replay = await PostConsentAsync("go.example", token, AndroidInstagramUserAgent);
        Assert.Equal(StatusCodes.Status404NotFound, replay.Status);
    }

    [Fact]
    public async Task Resolve_And_PostConsent_IosInterstitial_IssuesClaimCodeOnlyAfterConsent()
    {
        GivenStoreInterstitialLink("go.example", "ios-offer", ConsentMode.Full, "/offer/spring");

        // 1. Initial GET without consent stores no claim code and shows the zero-JS opt-in form.
        RenderedPage initial = await ResolveAsync("go.example", "ios-offer", IosInstagramUserAgent);

        Assert.Equal(StatusCodes.Status200OK, initial.Status);
        Assert.DoesNotContain("kyberware-code", initial.Html, StringComparison.Ordinal);
        Assert.Empty(_claimWriter.Records);
        Assert.Contains("action=\"/_dl/consent\"", initial.Html, StringComparison.Ordinal);
        Assert.Contains("form-action 'self';", initial.ContentSecurityPolicy, StringComparison.Ordinal);

        string token = ExtractHiddenToken(initial.Html);

        // 2. Explicit opt-in POST issues and displays the claim code without a redundant consent form.
        RenderedPage consented = await PostConsentAsync("go.example", token, IosInstagramUserAgent);

        Assert.Equal(StatusCodes.Status200OK, consented.Status);
        Assert.Contains("kyberware-code", consented.Html, StringComparison.Ordinal);
        Assert.Single(_claimWriter.Records);
        Assert.DoesNotContain("action=\"/_dl/consent\"", consented.Html, StringComparison.Ordinal);
        Assert.Contains("form-action 'none';", consented.ContentSecurityPolicy, StringComparison.Ordinal);
    }

    /// <summary>
    /// The visitor agrees to a text, so the text and the page after the consent are both in the language
    /// that the browser asks for.
    /// </summary>
    [Fact]
    public async Task Resolve_And_PostConsent_KeepTheLanguageOfTheVisitor()
    {
        GivenStoreInterstitialLink("go.example", "sk-offer", ConsentMode.Full, "/offer/spring");

        RenderedPage initial = await ResolveAsync("go.example", "sk-offer", IosInstagramUserAgent, acceptLanguage: "sk-SK,sk;q=0.9");
        RenderedPage consented = await PostConsentAsync(
            "go.example", ExtractHiddenToken(initial.Html), IosInstagramUserAgent, acceptLanguage: "sk-SK,sk;q=0.9");

        Assert.Contains(PageStrings.Slovak.ConsentPromptBody, WebUtility.HtmlDecode(initial.Html), StringComparison.Ordinal);
        Assert.Contains(PageStrings.Slovak.ConsentPromptSubmit, WebUtility.HtmlDecode(initial.Html), StringComparison.Ordinal);
        Assert.Contains(PageStrings.Slovak.ClaimCodeHeading, WebUtility.HtmlDecode(consented.Html), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_IosInterstitial_WithGpcHeader_StoresNoClaimCodeAndEmitsNoConsentForm()
    {
        GivenStoreInterstitialLink("go.example", "ios-gpc", ConsentMode.Full, "/offer/spring");

        RenderedPage page = await ResolveAsync("go.example", "ios-gpc", IosInstagramUserAgent, gpc: true);

        Assert.Equal(StatusCodes.Status200OK, page.Status);
        Assert.DoesNotContain("kyberware-code", page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("action=\"/_dl/consent\"", page.Html, StringComparison.Ordinal);
        Assert.Empty(_claimWriter.Records);
    }

    [Fact]
    public async Task PostConsent_WhenReplayGuardIsUnavailable_Returns503()
    {
        GivenStoreInterstitialLink("go.example", "outage-offer", ConsentMode.Full, "/offer/outage");

        var clock = new EdgeTestClock(Now);
        var cryptoOptions = new CryptoOptions
        {
            MasterSecret = CryptoTestKeys.MasterSecret,
            SigningAlgorithm = SignatureAlgorithms.Ed25519,
        };
        SigningKeyMaterial key = SigningKeyFactory.Generate(
            SignatureAlgorithms.Ed25519,
            SigningKeyPurposes.Token,
            notBefore: Now.AddDays(-1),
            notAfter: Now.AddDays(30));

        var unavailableCodec = new SignedTokenCodec(
            new StaticKeyRing(key, clock),
            new UnavailableReplayGuard(),
            Options.Create(cryptoOptions),
            clock);

        string unavailableToken = unavailableCodec.Issue(
            "kyberware:interstitial-consent",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["host"] = "go.example",
                ["slug"] = "outage-offer",
            },
            TimeSpan.FromMinutes(10));

        var outageResolver = new LinkResolver(
            _services.GetRequiredService<HybridCache>(),
            _links,
            _domains,
            SharedClassifier,
            _botVerifier,
            new RoutingEngine(clock),
            _sink,
            new StubClickIdCodec(),
            new IpHasher("unit-test-ip-hash-secret-0123456789"u8.ToArray(), TimeSpan.FromHours(24)),
            _guard,
            _metrics,
            new EdgeCacheOptions(),
            Options.Create(new EdgeOptions()),
            Options.Create(new EdgePrivacyOptions { IpStorage = IpStorageModes.Full }),
            Options.Create(new InterstitialOptions()),
            Options.Create(new EdgeClaimCodeOptions()),
            clock,
            NullLogger<LinkResolver>.Instance,
            new ClaimCodeGenerator("unit-test-claim-secret-0123456789abcdef"u8),
            _claimWriter,
            unavailableCodec);

        var context = new DefaultHttpContext { RequestServices = _services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Host = new HostString("go.example");
        context.Request.Path = "/_dl/consent";
        context.Request.Headers.UserAgent = AndroidInstagramUserAgent;
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.Body = FormOf(unavailableToken);

        using var body = new MemoryStream();
        context.Response.Body = body;

        IResult result = await outageResolver.HandleConsentAsync(context, TestContext.Current.CancellationToken);
        await result.ExecuteAsync(context);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
    }

    /// <summary>The connection stays open and the rest of the form never comes, so only a time limit can end the request.</summary>
    [Fact]
    public async Task PostConsent_AFormThatDoesNotArrive_GetsTheAnswerOfAnUnusableForm()
    {
        GivenStoreInterstitialLink("go.example", "slow-form", ConsentMode.Full, "/offer/slow");
        RenderedPage initial = await ResolveAsync("go.example", "slow-form", AndroidInstagramUserAgent);
        string token = ExtractHiddenToken(initial.Html);
        Pipe connection = new();
        await connection.Writer.WriteAsync(FormOf(token).ToArray(), TestContext.Current.CancellationToken);

        RenderedPage unusable = await PostConsentAsync("go.example", "unusable", AndroidInstagramUserAgent);
        RenderedPage slow = await PostConsentAsync(
                "go.example", token, AndroidInstagramUserAgent, body: connection.Reader.AsStream())
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status404NotFound, slow.Status);
        Assert.Equal(unusable.HtmlWithoutNonces, slow.HtmlWithoutNonces);
        Assert.Equal(StatusCodes.Status200OK, (await PostConsentAsync("go.example", token, AndroidInstagramUserAgent)).Status);
    }

    [Fact]
    public async Task PostConsent_WrongHostOrGpcHeader_IsRejected()
    {
        GivenStoreInterstitialLink("go.example", "offer", ConsentMode.Full, "/offer/1");
        RenderedPage initial = await ResolveAsync("go.example", "offer", AndroidInstagramUserAgent);
        string token = ExtractHiddenToken(initial.Html);

        RenderedPage wrongHost = await PostConsentAsync("other.example", token, AndroidInstagramUserAgent);
        Assert.Equal(StatusCodes.Status404NotFound, wrongHost.Status);

        RenderedPage gpcRejected = await PostConsentAsync("go.example", token, AndroidInstagramUserAgent, gpc: true);
        Assert.Equal(StatusCodes.Status403Forbidden, gpcRejected.Status);
        Assert.Single(_sink.Events);
    }

    [Fact]
    public async Task PostConsent_LinkWhoseStoredRulesCannotBeRead_AnswersTheSame404AsTheGet()
    {
        GivenStoreInterstitialLink("go.example", "broken-rules", ConsentMode.Full, "/offer/broken");
        RenderedPage initial = await ResolveAsync("go.example", "broken-rules", AndroidInstagramUserAgent);
        string token = ExtractHiddenToken(initial.Html);

        // While the form is open, the row's routing_rules document is edited into one the store cannot
        // read, so the store hands over an empty rule set, and the cached snapshot has made way for it.
        RoutingRule[] unreadable = DapperLinkStore.DecodeRoutingRules("{ not json", linkId: 42, NullLogger.Instance);
        Assert.Empty(unreadable);
        GivenStoreInterstitialLink("go.example", "broken-rules", ConsentMode.Full, "/offer/broken", unreadable);
        await _services.GetRequiredService<HybridCache>()
            .RemoveAsync(LinkCacheKeys.Link("go.example", "broken-rules"), TestContext.Current.CancellationToken);

        RenderedPage get = await ResolveAsync("go.example", "broken-rules", AndroidInstagramUserAgent);
        RenderedPage consented = await PostConsentAsync("go.example", token, AndroidInstagramUserAgent);

        Assert.Equal(StatusCodes.Status404NotFound, get.Status);
        Assert.Equal(StatusCodes.Status404NotFound, consented.Status);
        Assert.Equal(get.HtmlWithoutNonces, consented.HtmlWithoutNonces);
        Assert.DoesNotContain("play.google.com", consented.Html, StringComparison.Ordinal);
        Assert.Equal(DecisionNames.NotFound, _sink.Events[^1].Decision);
    }

    private void GivenStoreInterstitialLink(
        string host,
        string slug,
        ConsentMode mode,
        string deeplinkPath,
        RoutingRule[]? routingRules = null)
    {
        LinkSnapshot link = new()
        {
            Id = 42,
            TenantId = TenantA,
            DomainId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Slug = slug,
            TargetUrl = "https://shop.example/summer",
            DeeplinkPath = deeplinkPath,
            RoutingRules = routingRules ??
            [
                new RoutingRule
                {
                    Id = "store-interstitial",
                    Then = new RuleAction
                    {
                        Action = RoutingActionKind.AppOrStore,
                        DeeplinkPath = deeplinkPath,
                        Interstitial = InterstitialMode.Always,
                    },
                },
            ],
            Og = new OgMeta { Title = "Offer" },
            Utm = ReadOnlyDictionary<string, string>.Empty,
            IsActive = true,
            TenantConsentMode = mode,
            IosCustomScheme = "myapp",
            AndroidCustomScheme = "myapp",
            IosStoreUrl = "https://apps.apple.com/app/id123456",
            AndroidStoreUrl = "https://play.google.com/store/apps/details?id=com.example.app",
        };

        _links.FindAsync(host, slug, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<LinkSnapshot?>(link));
    }

    private async Task<RenderedPage> ResolveAsync(
        string host,
        string slug,
        string userAgent,
        bool gpc = false,
        string? acceptLanguage = null)
    {
        var context = new DefaultHttpContext { RequestServices = _services };
        context.Request.Method = HttpMethods.Get;
        context.Request.Host = new HostString(host);
        context.Request.Path = "/" + slug;
        context.Request.Headers.UserAgent = userAgent;
        context.Request.Headers.AcceptLanguage = acceptLanguage;
        if (gpc)
        {
            context.Request.Headers["Sec-GPC"] = "1";
        }

        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");

        using var body = new MemoryStream();
        context.Response.Body = body;

        IResult result = await _resolver.ResolveAsync(context, slug, TestContext.Current.CancellationToken);
        await result.ExecuteAsync(context);

        return new RenderedPage(context.Response.StatusCode, context.Response.Headers, body.ToArray());
    }

    private async Task<RenderedPage> PostConsentAsync(
        string host,
        string token,
        string userAgent,
        bool gpc = false,
        string? acceptLanguage = null,
        Stream? body = null)
    {
        var context = new DefaultHttpContext { RequestServices = _services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Host = new HostString(host);
        context.Request.Path = "/_dl/consent";
        context.Request.Headers.UserAgent = userAgent;
        context.Request.Headers.AcceptLanguage = acceptLanguage;
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.Body = body ?? FormOf(token);

        if (gpc)
        {
            context.Request.Headers["Sec-GPC"] = "1";
        }

        using var page = new MemoryStream();
        context.Response.Body = page;

        IResult result = await _resolver.HandleConsentAsync(context, TestContext.Current.CancellationToken);
        await result.ExecuteAsync(context);

        return new RenderedPage(context.Response.StatusCode, context.Response.Headers, page.ToArray());
    }

    private static MemoryStream FormOf(string token) => new(Encoding.ASCII.GetBytes("token=" + Uri.EscapeDataString(token)));

    private static string ExtractHiddenToken(string html)
    {
        Match match = HiddenTokenRegex().Match(html);
        Assert.True(match.Success, "Expected hidden consent token input in HTML.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    [GeneratedRegex("<input type=\"hidden\" name=\"token\" value=\"([^\"]+)\">", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenTokenRegex();

    private sealed class RecordingClickSink : IClickEventSink
    {
        internal List<ClickEvent> Events { get; } = [];
        public long DroppedCount => 0;

        public bool TryWrite(ClickEvent clickEvent)
        {
            Events.Add(clickEvent);
            return true;
        }
    }

    private sealed class RecordingClaimCodeWriter : IClaimCodeWriter
    {
        internal List<ClaimCodeRecord> Records { get; } = [];

        public ValueTask<bool> TryWriteAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
        {
            Records.Add(record);
            return ValueTask.FromResult(true);
        }
    }

    private sealed class StubClickIdCodec : IClickIdCodec
    {
        private int _counter;

        public string New(DateTimeOffset occurredAt) =>
            "clk" + Interlocked.Increment(ref _counter).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public bool TryDecode(string clickId, out DateTimeOffset occurredAt, out long sequence)
        {
            occurredAt = default;
            sequence = 0;
            return false;
        }
    }

    private sealed class StaticKeyRing : IKeyRing
    {
        internal StaticKeyRing(SigningKeyMaterial material, TimeProvider timeProvider)
        {
            CurrentSigner = SigningKeyFactory.CreateSigner(material);
            Verifier = new MultiAlgorithmVerifier(
                [material.AlgorithmId],
                [SigningKeyFactory.CreateVerificationKey(material)],
                timeProvider);
        }

        public ISigner CurrentSigner { get; }
        public IVerifier Verifier { get; }
        public JwksDocument GetJwks() => throw new NotSupportedException();
    }

    private sealed class UnavailableReplayGuard : ITokenReplayGuard
    {
        public ValueTask<bool> TryConsumeAsync(string jti, DateTimeOffset expiresAt, CancellationToken ct) =>
            ValueTask.FromResult(false);

        public ValueTask<TokenConsumeOutcome> ConsumeAsync(string jti, DateTimeOffset expiresAt, CancellationToken ct) =>
            ValueTask.FromResult(TokenConsumeOutcome.Unavailable);
    }
}
