using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.RegularExpressions;

using Kyberware.Crypto;
using Kyberware.Domain.Analytics;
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
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using NSubstitute;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// How the resolve pipeline issues the claim code the iOS interstitial shows: only a code whose row is
/// stored for this click is shown, a code the tenant already holds live for another click is drawn again,
/// no code is stored that the page will not show, and the code lives as long as the edge is configured.
/// </summary>
/// <remarks>
/// The collision case is the one that matters most. A six character code is eventually drawn twice, and
/// the writer leaves a live row alone; showing the second click a code whose row belongs to the first
/// would attribute the second install to the first click.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2012:Use ValueTasks correctly",
    Justification = "NSubstitute records ValueTask returns in test setup.")]
public sealed partial class ClaimCodeIssuanceTests
{
    private const string IosSafariUserAgent =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) "
        + "Version/18.0 Mobile/15E148 Safari/604.1";

    private const string Host = "go.example";
    private const string StoreUrl = "https://apps.apple.com/app/id123456";

    private static readonly DateTimeOffset Now = new(2026, 9, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly ClientClassifier SharedClassifier =
        new(NullGeoIpResolver.Instance, Options.Create(new EdgeOptions()));

    [Fact]
    public async Task Interstitial_WhenTheFirstDrawsCollide_ShowsTheCodeWhoseRowWasStored()
    {
        await using Harness harness = new();
        harness.Writer.Collisions = 2;

        RenderedPage page = await harness.ResolveAsync("offer");

        // Three draws, two refused, and the code on the page is the one the third stored.
        Assert.Equal(3, harness.Writer.Attempts.Count);
        ClaimCodeRecord stored = Assert.Single(harness.Writer.Stored);
        Assert.Same(harness.Writer.Attempts[^1], stored);
        Assert.Equal(stored.CodeHash, harness.Generator.HashOf(ShownCode(page.Html)));

        foreach (ClaimCodeRecord refused in harness.Writer.Attempts.Take(2))
        {
            Assert.NotEqual(refused.CodeHash, harness.Generator.HashOf(ShownCode(page.Html)));
        }

        string[] expected = ["redrawn", "redrawn"];
        Assert.Equal(expected, harness.Collisions);
    }

    [Fact]
    public async Task Interstitial_WhenEveryDrawCollides_IsServedWithoutACode()
    {
        await using Harness harness = new();
        harness.Writer.Collisions = int.MaxValue;

        RenderedPage page = await harness.ResolveAsync("offer");

        // The bound holds, nothing is shown, and the page still offers the store.
        Assert.Equal(StatusCodes.Status200OK, page.Status);
        Assert.Equal(3, harness.Writer.Attempts.Count);
        Assert.Empty(harness.Writer.Stored);
        Assert.DoesNotContain("kyberware-code", page.Html, StringComparison.Ordinal);
        Assert.Contains("href=\"" + StoreUrl, page.Html, StringComparison.Ordinal);
        string[] expected = ["redrawn", "redrawn", "abandoned"];
        Assert.Equal(expected, harness.Collisions);
    }

    [Fact]
    public async Task Interstitial_ShowingACode_DoesNotLeaveForTheStoreOnItsOwn()
    {
        await using Harness harness = new();

        RenderedPage page = await harness.ResolveAsync("offer");

        Assert.Contains("kyberware-code", page.Html, StringComparison.Ordinal);

        // The store anchor stays; the timed redirect, its controls and its script do not.
        Assert.Contains("id=\"kyberware-continue\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("href=\"" + StoreUrl, page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-kyberware-delay", page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"kyberware-stop\"", page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_WithoutACode_KeepsTheTimedRedirect()
    {
        // aggregate_only cannot redeem a code, so none is issued and the page behaves as it always has.
        await using Harness harness = new();

        RenderedPage page = await harness.ResolveAsync("offer", ConsentMode.AggregateOnly);

        Assert.Empty(harness.Writer.Attempts);
        Assert.DoesNotContain("kyberware-code", page.Html, StringComparison.Ordinal);
        Assert.Contains("data-kyberware-delay=\"1200\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("<script", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_ByDefault_StoresAndStatesAOneHourLifetime()
    {
        await using Harness harness = new();

        RenderedPage page = await harness.ResolveAsync("offer");

        ClaimCodeRecord stored = Assert.Single(harness.Writer.Stored);
        Assert.Equal(Now, stored.CreatedAt);
        Assert.Equal(TimeSpan.FromMinutes(60), stored.ExpiresAt - stored.CreatedAt);
        Assert.Contains("valid for 60 minutes", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_StoresAndStatesTheConfiguredLifetime()
    {
        await using Harness harness = new(claimCodes: new EdgeClaimCodeOptions { TtlMinutes = 15 });

        RenderedPage page = await harness.ResolveAsync("offer");

        ClaimCodeRecord stored = Assert.Single(harness.Writer.Stored);
        Assert.Equal(TimeSpan.FromMinutes(15), stored.ExpiresAt - stored.CreatedAt);
        Assert.Contains("valid for 15 minutes", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_WithClaimCodesSwitchedOff_StoresAndShowsNoCode()
    {
        await using Harness harness = new(claimCodes: new EdgeClaimCodeOptions { Enabled = false });

        RenderedPage page = await harness.ResolveAsync("offer");

        Assert.Empty(harness.Writer.Attempts);
        Assert.DoesNotContain("kyberware-code", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_ThatHidesTheClaimCode_StoresNone()
    {
        await using Harness harness = new(interstitial: new InterstitialOptions { ShowClaimCode = false });

        RenderedPage page = await harness.ResolveAsync("offer");

        Assert.Equal(StatusCodes.Status200OK, page.Status);
        Assert.Empty(harness.Writer.Attempts);
        Assert.DoesNotContain("kyberware-code", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_SwitchedOff_RedirectsAndStoresNoCode()
    {
        await using Harness harness = new(interstitial: new InterstitialOptions { Enabled = false });

        RenderedPage page = await harness.ResolveAsync("offer");

        Assert.Equal(StatusCodes.Status302Found, page.Status);
        Assert.Empty(harness.Writer.Attempts);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(60, true)]
    [InlineData(1440, true)]
    [InlineData(1441, false)]
    public void TtlMinutes_IsValidatedAgainstItsRange(int minutes, bool valid)
    {
        EdgeClaimCodeOptions options = new() { TtlMinutes = minutes };
        List<ValidationResult> results = [];

        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true));
    }

    private static string ShownCode(string html)
    {
        Match match = ShownCodeRegex().Match(html);
        Assert.True(match.Success, "Expected a claim code on the page.");

        return match.Groups[1].Value;
    }

    [GeneratedRegex("<span class=\"kyberware-code\" aria-label=\"[^\"]*\">([A-Z0-9]{6})</span>", RegexOptions.CultureInvariant)]
    private static partial Regex ShownCodeRegex();

    /// <summary>One resolver with its own options, writer, metrics and service provider.</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly EdgeMetrics _metrics;
        private readonly NotFoundEnumerationGuard _guard;
        private readonly MeterListener _listener = new();
        private readonly List<string> _collisions = [];
        private readonly ILinkStore _links = Substitute.For<ILinkStore>();
        private readonly IDomainConfigStore _domains = Substitute.For<IDomainConfigStore>();
        private readonly LinkResolver _resolver;

        internal Harness(InterstitialOptions? interstitial = null, EdgeClaimCodeOptions? claimCodes = null)
        {
            IOptions<InterstitialOptions> pageOptions = Options.Create(interstitial ?? new InterstitialOptions());

            // The page reads its options from the request services; the resolver gets the same instance,
            // as it does from the container in the shipped host.
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddHybridCache();
            services.AddMetrics();
            services.AddSingleton(pageOptions);
            _services = services.BuildServiceProvider();

            IMeterFactory meterFactory = _services.GetRequiredService<IMeterFactory>();
            _metrics = new EdgeMetrics(meterFactory, new DomainVerificationFailureRegistry());

            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && string.Equals(instrument.Name, "kyberware.claim_code.collisions", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (string.Equals(tag.Key, "outcome", StringComparison.Ordinal))
                    {
                        lock (_collisions)
                        {
                            _collisions.Add((string)tag.Value!);
                        }
                    }
                }
            });
            _listener.Start();

            var clock = new EdgeTestClock(Now);

            _guard = new NotFoundEnumerationGuard(
                Options.Create(new EdgeRateLimitOptions()),
                clock,
                _metrics,
                NullLogger<NotFoundEnumerationGuard>.Instance);

            _resolver = new LinkResolver(
                _services.GetRequiredService<HybridCache>(),
                _links,
                _domains,
                SharedClassifier,
                Substitute.For<IBotVerifier>(),
                new RoutingEngine(clock),
                new DiscardingClickSink(),
                new CountingClickIdCodec(),
                new IpHasher("unit-test-ip-hash-secret-0123456789"u8.ToArray(), TimeSpan.FromHours(24)),
                _guard,
                _metrics,
                new EdgeCacheOptions(),
                Options.Create(new EdgeOptions()),
                Options.Create(new EdgePrivacyOptions()),
                pageOptions,
                Options.Create(claimCodes ?? new EdgeClaimCodeOptions()),
                clock,
                NullLogger<LinkResolver>.Instance,
                Generator,
                Writer);

            _domains.GetDomainAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromResult<DomainRuntimeConfig?>(null));
        }

        internal ClaimCodeGenerator Generator { get; } = new("unit-test-claim-secret-0123456789abcdef"u8);

        internal ScriptedClaimCodeWriter Writer { get; } = new();

        /// <summary>The <c>outcome</c> tag of every collision counted so far, in order.</summary>
        internal IReadOnlyList<string> Collisions
        {
            get
            {
                lock (_collisions)
                {
                    return [.. _collisions];
                }
            }
        }

        internal async Task<RenderedPage> ResolveAsync(
            string slug,
            ConsentMode mode = ConsentMode.Full,
            string query = "?dl_consent=all")
        {
            _links.FindAsync(Host, slug, Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromResult<LinkSnapshot?>(StoreInterstitialLink(slug, mode)));

            var context = new DefaultHttpContext { RequestServices = _services };
            context.Request.Method = HttpMethods.Get;
            context.Request.Host = new HostString(Host);
            context.Request.Path = "/" + slug;
            context.Request.QueryString = new QueryString(query);
            context.Request.Headers.UserAgent = IosSafariUserAgent;
            context.Request.Headers.AcceptLanguage = "en";
            context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");

            using var body = new MemoryStream();
            context.Response.Body = body;

            IResult result = await _resolver.ResolveAsync(context, slug, TestContext.Current.CancellationToken);
            await result.ExecuteAsync(context);

            return new RenderedPage(context.Response.StatusCode, context.Response.Headers, body.ToArray());
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Dispose();
            _guard.Dispose();
            _metrics.Dispose();
            await _services.DisposeAsync();
        }

        private static LinkSnapshot StoreInterstitialLink(string slug, ConsentMode mode) => new()
        {
            Id = 42,
            TenantId = TenantA,
            DomainId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Slug = slug,
            TargetUrl = "https://shop.example/summer",
            DeeplinkPath = "/offer/spring",
            RoutingRules =
            [
                new RoutingRule
                {
                    Id = "store-interstitial",
                    Then = new RuleAction
                    {
                        Action = RoutingActionKind.AppOrStore,
                        DeeplinkPath = "/offer/spring",
                        Interstitial = InterstitialMode.Always,
                    },
                },
            ],
            Og = new OgMeta { Title = "Offer" },
            Utm = ReadOnlyDictionary<string, string>.Empty,
            IsActive = true,
            TenantConsentMode = mode,
            IosCustomScheme = "myapp",
            IosStoreUrl = StoreUrl,
        };
    }

    /// <summary>
    /// A writer that reports the next <see cref="Collisions"/> codes as already live for another click
    /// and stores everything after them.
    /// </summary>
    private sealed class ScriptedClaimCodeWriter : IClaimCodeWriter
    {
        internal int Collisions { get; set; }

        internal List<ClaimCodeRecord> Attempts { get; } = [];

        internal List<ClaimCodeRecord> Stored { get; } = [];

        public ValueTask<bool> TryWriteAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
        {
            Attempts.Add(record);

            if (Collisions > 0)
            {
                Collisions--;
                return ValueTask.FromResult(false);
            }

            Stored.Add(record);
            return ValueTask.FromResult(true);
        }
    }

    private sealed class DiscardingClickSink : IClickEventSink
    {
        public long DroppedCount => 0;

        public bool TryWrite(ClickEvent clickEvent) => true;
    }

    private sealed class CountingClickIdCodec : IClickIdCodec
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
}
