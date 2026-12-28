using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Net;

using Kyberware.Crypto;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Links;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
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

/// <summary>What a click event has from the client address with each value of <c>Kyberware:Privacy:IpStorage</c>.</summary>
[SuppressMessage("Reliability", "CA2012:Use ValueTasks correctly", Justification = "NSubstitute records ValueTask returns in test setup.")]
public sealed class IpStorageTests
{
    /// <summary>The visitor agreed to everything, so only the setting limits the event. The reports by country need the country.</summary>
    [Theory]
    [InlineData(IpStorageModes.None, false, null)]
    [InlineData(IpStorageModes.HashOnly, true, null)]
    [InlineData(IpStorageModes.Prefix, true, "203.0.113.0/24")]
    [InlineData(IpStorageModes.Full, true, "203.0.113.0/24")]
    public async Task AValue_LimitsTheHashAndTheNetwork_ButNotTheCountryAndTheRegion(string ipStorage, bool hash, string? network)
    {
        EdgeTestClock clock = new(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
        ServiceCollection registrations = new();
        _ = registrations.AddLogging().AddHybridCache();
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using EdgeMetrics metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());
        using NotFoundEnumerationGuard guard = new(
            Options.Create(new EdgeRateLimitOptions()), clock, metrics, NullLogger<NotFoundEnumerationGuard>.Instance);

        ILinkStore links = Substitute.For<ILinkStore>();
        _ = links.FindAsync("go.example", "autumn", Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult<LinkSnapshot?>(new LinkSnapshot
        {
            Id = 1,
            TenantId = Guid.NewGuid(),
            DomainId = Guid.NewGuid(),
            Slug = "autumn",
            TargetUrl = "https://shop.example/",
            RoutingRules = [new RoutingRule { Id = "default", Then = new RuleAction { Action = RoutingActionKind.Web, Url = "https://shop.example/" } }],
            Og = new OgMeta(),
            Utm = ReadOnlyDictionary<string, string>.Empty,
            IsActive = true,
            TenantConsentMode = ConsentMode.Full,
        }));
        IClientClassifier classifier = Substitute.For<IClientClassifier>();
        _ = classifier.Classify(Arg.Any<ClientRequest>()).Returns(new ClientContext
        {
            Platform = Platform.Desktop,
            DeviceClass = DeviceClass.Desktop,
            Channel = ClientChannel.Browser,
            Country = "SK",
            Region = "BL",
            ReceivedAt = clock.Now,
        });
        IClickEventSink sink = Substitute.For<IClickEventSink>();

        LinkResolver resolver = new(
            services.GetRequiredService<HybridCache>(),
            links,
            Substitute.For<IDomainConfigStore>(),
            classifier,
            Substitute.For<IBotVerifier>(),
            new RoutingEngine(clock),
            sink,
            Substitute.For<IClickIdCodec>(),
            new IpHasher("unit-test-ip-hash-secret-0123456789"u8.ToArray(), TimeSpan.FromHours(24)),
            guard,
            metrics,
            new EdgeCacheOptions(),
            Options.Create(new EdgeOptions()),
            Options.Create(new EdgePrivacyOptions { IpStorage = ipStorage }),
            Options.Create(new InterstitialOptions()),
            Options.Create(new EdgeClaimCodeOptions()),
            clock,
            NullLogger<LinkResolver>.Instance);
        DefaultHttpContext visit = new() { RequestServices = services };
        visit.Request.Method = HttpMethods.Get;
        visit.Request.Host = new HostString("go.example");
        visit.Request.Path = "/autumn";
        visit.Request.QueryString = new QueryString("?dl_consent=all");
        visit.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.9");

        _ = await resolver.ResolveAsync(visit, "autumn", TestContext.Current.CancellationToken);

        ClickEvent click = Assert.IsType<ClickEvent>(Assert.Single(sink.ReceivedCalls()).GetArguments()[0]);
        Assert.Equal((hash, network, "SK", "BL"), (click.IpHash is not null, click.IpPrefix, click.Country, click.Region));
    }
}
