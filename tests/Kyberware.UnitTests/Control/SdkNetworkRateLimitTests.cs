using System.Collections.ObjectModel;
using System.Net;
using System.Threading.RateLimiting;

using Kyberware.Control.Features.Attribution;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.UnitTests.Crypto;
using Kyberware.UnitTests.Persistence;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using StackExchange.Redis;

using Xunit;

using MockRedis = Kyberware.UnitTests.Persistence.ValkeyRateLimitStoreTests.MockRedis;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The per-installation limits of <c>/v1/resolve</c> and <c>/v1/events</c> are keyed on
/// <c>install_id</c>, which the caller chooses. The per-network limits are what bounds a client that
/// sends a fresh one every time, so they have to count across installations, stay separate per
/// network and tenant, and be possible to switch off.
/// </summary>
public sealed class SdkNetworkRateLimitTests
{
    private const string NetworkA = "tenant-1|203.0.113.0/24";
    private const string NetworkB = "tenant-1|198.51.100.0/24";

    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherTenant = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly AttributedLink Campaign =
        new(77, Tenant, DeeplinkPath: null, Campaign: null, Title: null, ReadOnlyDictionary<string, string>.Empty);

    [Fact]
    public async Task Resolve_FromOneNetwork_IsRefusedOnceItsBudgetIsSpent_WhateverTheInstallIds()
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { ResolvePerNetworkPerMinute = 3 });

        for (int i = 0; i < 3; i++)
        {
            using RateLimitLease granted = await limiters.AcquireResolveFromNetworkAsync(NetworkA, Ct);
            Assert.True(granted.IsAcquired, "call " + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + " is within the budget");
        }

        using RateLimitLease refused = await limiters.AcquireResolveFromNetworkAsync(NetworkA, Ct);
        Assert.False(refused.IsAcquired);
        Assert.NotNull(AttributionRateLimiters.RetryAfter(refused));

        // Another network is not charged for the first one's traffic.
        using RateLimitLease other = await limiters.AcquireResolveFromNetworkAsync(NetworkB, Ct);
        Assert.True(other.IsAcquired);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownSlugs_AreOneOfThirtyCalls_AndThenTheNetworkIsBlocked(bool withValkey)
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 90 }, withValkey);

        for (int i = 0; i < 3; i++)
        {
            // A slug that exists costs nothing.
            Assert.True(await limiters.MayTellAsync(NetworkA, Link("campaign"), Campaign, Tenant, Ct));
            Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
            Assert.True(await limiters.MayTellAsync(NetworkA, Link($"guess-{i}"), found: null, Tenant, Ct));
        }

        // A call that passed the check before the others were charged gets no answer either, whether its slug exists or not.
        Assert.False(await limiters.MayTellAsync(NetworkA, Link("guess-3"), found: null, Tenant, Ct));
        Assert.False(await limiters.MayTellAsync(NetworkA, Link("campaign"), Campaign, Tenant, Ct));
        Assert.True(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
        Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkB, Ct));

        // The block itself takes no permit of the other limit.
        using RateLimitLease lease = await limiters.AcquireLinkResolveFromNetworkAsync(NetworkA, Ct);
        Assert.True(lease.IsAcquired);
    }

    /// <summary>With Valkey, the counter of the network is compared with the limit, and each counter reaches 0.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zero_SwitchesTheLimitForUnknownSlugsOffToo(bool withValkey)
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 0 }, withValkey);

        for (int i = 0; i < 100; i++)
        {
            using RateLimitLease lease = await limiters.AcquireLinkResolveFromNetworkAsync(NetworkA, Ct);
            Assert.True(lease.IsAcquired);
            Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
            Assert.True(await limiters.MayTellAsync(NetworkA, Link($"guess-{i}"), found: null, Tenant, Ct));
            Assert.True(await limiters.MayTellAsync(NetworkA, Link("campaign"), Campaign, Tenant, Ct));
        }
    }

    /// <summary>
    /// An app asks for the link and reports the open too, and many people can tap the same deleted link. This is no guessing,
    /// and only the first look-up costs the network something.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameUnknownSlug_IsChargedOnce(bool withValkey)
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 60 }, withValkey);

        for (int i = 0; i < 100; i++)
        {
            Assert.True(await limiters.MayTellAsync(NetworkA, Link("deleted"), found: null, Tenant, Ct));
            Assert.True(await limiters.MayTellAsync(NetworkB, Link("deleted"), found: null, Tenant, Ct));
        }

        // The same slug on another domain is another short link.
        Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
        Assert.True(await limiters.MayTellAsync(NetworkA, new ReportedLink("other.example.com", "deleted"), found: null, Tenant, Ct));
        Assert.True(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
        Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkB, Ct));

        // After that, the network learns nothing, also about a slug that it paid for.
        Assert.False(await limiters.MayTellAsync(NetworkA, Link("deleted"), found: null, Tenant, Ct));
    }

    /// <summary>
    /// The answer about these links is the one about a slug that does not exist. If they cost nothing, the rest of the budget would
    /// tell that they exist.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ALinkThatTheClientMustNotKnow_IsChargedLikeASlugWithoutALink(bool ofAnotherTenant, bool withValkey)
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 60 }, withValkey);
        AttributedLink hidden = ofAnotherTenant ? Campaign with { TenantId = OtherTenant } : Campaign with { IsServable = false };

        Assert.True(await limiters.MayTellAsync(NetworkA, Link("hidden"), hidden, Tenant, Ct));
        Assert.True(await limiters.MayTellAsync(NetworkA, Link("hidden"), hidden, Tenant, Ct));
        Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));

        Assert.True(await limiters.MayTellAsync(NetworkA, Link("guess"), found: null, Tenant, Ct));
        Assert.True(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
    }

    [Theory]
    [InlineData("8.8.8.8", "8.8.8.0/24")]
    [InlineData("::ffff:8.8.8.8", "8.8.8.0/24")]
    [InlineData("2606:4700:4700::1111", "260647004700::/48")]
    [InlineData(null, "unknown")]
    [InlineData("10.1.2.3", "private")]
    [InlineData("172.28.0.5", "private")]
    [InlineData("192.168.1.10", "private")]
    [InlineData("100.64.0.1", "private")]
    [InlineData("127.0.0.1", "private")]
    [InlineData("::1", "private")]
    [InlineData("fd00::5", "private")]
    [InlineData("fe80::1", "private")]
    [InlineData("::ffff:10.1.2.3", "private")]
    public void TheCallersWithoutAPublicAddress_AreOneNetworkOfTheirTenant(string? address, string network)
    {
        using var limiters = Limiters(new AttributionRateLimitOptions());

        Assert.Equal("11111111111111111111111111111111|" + network, limiters.KeyOf(Tenant, address is null ? null : IPAddress.Parse(address)));
    }

    /// <summary>
    /// The address does not tell these clients apart, so their key holds all users of an app. With the limits of one network, one of
    /// them could close the routes for all others with some requests.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCallersWithoutAPublicAddress_ShareTwentyTimesTheLimitsOfOneNetwork(bool withValkey)
    {
        // For one network: 3 calls of resolve, 60 calls of resolve-link, 2 unknown slugs, and 250 events.
        using var limiters = Limiters(
            new AttributionRateLimitOptions { ResolvePerNetworkPerMinute = 3, LinkResolvePerNetworkPerMinute = 60, EventsPerNetworkPerMinute = 250 },
            withValkey);

        Assert.Equal((3, 60, 2, 2), await CountAsync("8.8.8.8"));
        Assert.Equal((60, 1200, 40, 50), await CountAsync("172.28.0.1", "10.0.0.1", "192.168.1.10", "fd00::5"));

        async Task<(int Resolves, int LinkResolves, int Slugs, int Batches)> CountAsync(params string[] addresses)
        {
            string[] keys = [.. addresses.Select(address => limiters.KeyOf(Tenant, IPAddress.Parse(address)))];

            return (
                await AnswersAsync(async (key, _) => IsAcquired(await limiters.AcquireResolveFromNetworkAsync(key, Ct))),
                await AnswersAsync(async (key, _) => IsAcquired(await limiters.AcquireLinkResolveFromNetworkAsync(key, Ct))),
                await AnswersAsync((key, i) => limiters.MayTellAsync(key, Link($"guess-{i}"), found: null, Tenant, Ct).AsTask()),
                await AnswersAsync(async (key, _) => IsAcquired(await limiters.AcquireEventsFromNetworkAsync(key, 100, Ct))));

            async Task<int> AnswersAsync(Func<string, int, Task<bool>> ask)
            {
                int count = 0;

                while (count < 2_000 && await ask(keys[count % keys.Length], count))
                {
                    count++;
                }

                return count;
            }
        }

        static bool IsAcquired(RateLimitLease lease)
        {
            using (lease)
            {
                return lease.IsAcquired;
            }
        }
    }

    /// <summary>The operator must hear that all clients share one limit, but not with each request.</summary>
    [Fact]
    public void AnAddressThatIsNotPublic_CausesOneWarning()
    {
        CapturingLogger log = new();
        using var limiters = new AttributionRateLimiters(Options.Create(new AttributionRateLimitOptions()), logger: log);

        _ = limiters.KeyOf(Tenant, IPAddress.Parse("8.8.8.8"));
        _ = limiters.KeyOf(Tenant, address: null);
        Assert.Empty(log.Lines);

        _ = limiters.KeyOf(Tenant, IPAddress.Parse("172.28.0.1"));
        _ = limiters.KeyOf(OtherTenant, IPAddress.Parse("10.0.0.1"));

        (LogLevel level, int id, string text) = Assert.Single(log.Lines);
        Assert.Equal(5304, id);
        Assert.Equal(LogLevel.Warning, level);
        Assert.All(
            ["20 times", "X-Forwarded-For", "Kyberware:Control:Network", "UseForwardedHeaders", "KnownNetworks", "KnownProxies", "ForwardLimit"],
            setting => Assert.Contains(setting, text, StringComparison.Ordinal));
        Assert.DoesNotContain("172.28", text, StringComparison.Ordinal);
    }

    /// <summary>One network must not keep all places of a replica, and the clients without a public address must not either.</summary>
    [Theory]
    [InlineData("8.8.8.8", "8.8.8.9", 4)]
    [InlineData("10.0.0.1", "192.168.7.7", 8)]
    public void LargeBodies_OfOneKey_GetOnlySomeOfThePlaces(string address, string sameKey, int count)
    {
        using var limiters = Limiters(new AttributionRateLimitOptions());

        RateLimitLease[] places = [.. Enumerable.Range(0, count).SelectMany(_ => Take(Tenant, address))];
        Assert.Equal(2 * count, places.Length);
        Assert.All(places, static place => Assert.True(place.IsAcquired));
        Assert.False(Take(Tenant, sameKey)[0].IsAcquired);
        Assert.All(Take(OtherTenant, address), static place => Assert.True(place.IsAcquired));
        Assert.All(Take(Tenant, "1.1.1.1"), static place => Assert.True(place.IsAcquired));

        foreach (RateLimitLease place in places)
        {
            place.Dispose();
        }

        Assert.All(Take(Tenant, sameKey), static place => Assert.True(place.IsAcquired));

        RateLimitLease[] Take(Guid tenant, string from)
        {
            List<RateLimitLease> taken = [];

            foreach (RateLimitLease place in limiters.AcquireLargeBody(limiters.KeyOf(tenant, IPAddress.Parse(from))))
            {
                taken.Add(place);

                if (!place.IsAcquired)
                {
                    break;
                }
            }

            return [.. taken];
        }
    }

    /// <summary>Two tenants whose clients have no public address must not keep the places that the clients of other tenants need.</summary>
    [Fact]
    public void LargeBodies_OfTwoTenantsWithoutAPublicAddress_LeaveHalfOfThePlaces() => Assert.Equal(
        AttributionRateLimiters.LargeBodies / 2, 2 * AttributionRateLimiters.LargeBodiesWithoutAPublicAddress);

    /// <summary>
    /// The answers of Valkey come after all of these calls started. If the question and the charge were two steps, each call
    /// would pass the question, and the last slug would be found.
    /// </summary>
    [Fact]
    public async Task SlugsOfTheSameMoment_GetNoMoreAnswersThanOneAfterTheOther()
    {
        (IConnectionMultiplexer redis, ValkeyRateLimitStoreTests.MockRedisState valkey) = MockRedis.Create();
        using var limiters = Limiters(new AttributionRateLimitOptions { LinkResolvePerNetworkPerMinute = 60 }, redis);
        valkey.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<bool>[] calls =
        [
            .. Enumerable.Range(0, 3).Select(i => limiters.MayTellAsync(NetworkA, Link($"guess-{i}"), found: null, Tenant, Ct).AsTask()),
            limiters.MayTellAsync(NetworkA, Link("campaign"), Campaign, Tenant, Ct).AsTask(),
        ];
        valkey.Hold.SetResult();
        bool[] answers = await Task.WhenAll(calls);

        Assert.Equal([true, true, false, false], answers);
    }

    [Fact]
    public async Task Events_AreChargedPerEvent_AgainstTheNetwork()
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { EventsPerNetworkPerMinute = 250 });

        using (RateLimitLease first = await limiters.AcquireEventsFromNetworkAsync(NetworkA, 120, Ct))
        {
            Assert.True(first.IsAcquired);
        }

        using (RateLimitLease second = await limiters.AcquireEventsFromNetworkAsync(NetworkA, 120, Ct))
        {
            Assert.True(second.IsAcquired);
        }

        using RateLimitLease third = await limiters.AcquireEventsFromNetworkAsync(NetworkA, 120, Ct);
        Assert.False(third.IsAcquired);
    }

    [Theory]
    [InlineData(1, 300, 1)]
    [InlineData(1, 10_485, 1)]
    [InlineData(1, 20_970, 2)]
    [InlineData(1, 1024 * 1024, 100)]
    [InlineData(100, 30_000, 100)]
    [InlineData(100, 1024 * 1024, 100)]
    public void ABatch_CostsItsNetworkItsEvents_OrItsSize(int events, long bytes, int cost)
    {
        Assert.Equal(cost, AttributionRateLimiters.CostOf(events, bytes));
    }

    [Fact]
    public async Task ABatchLargerThanTheNetworkLimit_IsCappedRatherThanThrowing()
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { EventsBurstLimit = 120, EventsPerNetworkPerMinute = 120 });

        using RateLimitLease lease = await limiters.AcquireEventsFromNetworkAsync(NetworkA, 500, Ct);

        Assert.True(lease.IsAcquired);
    }

    [Fact]
    public async Task Zero_SwitchesTheNetworkLimitsOff()
    {
        using var limiters = Limiters(new AttributionRateLimitOptions { ResolvePerNetworkPerMinute = 0, EventsPerNetworkPerMinute = 0 });

        for (int i = 0; i < 50; i++)
        {
            using RateLimitLease resolve = await limiters.AcquireResolveFromNetworkAsync(NetworkA, Ct);
            using RateLimitLease events = await limiters.AcquireEventsFromNetworkAsync(NetworkA, 100, Ct);
            Assert.True(resolve.IsAcquired && events.IsAcquired);
        }
    }

    [Fact]
    public void TheDefaults_AreValid_AndBoundARotatingClient()
    {
        var defaults = new AttributionRateLimitOptions();

        Assert.True(new AttributionOptionsValidator().Validate(null, defaults).Succeeded);
        Assert.InRange(defaults.ResolvePerNetworkPerMinute, 1, 10_000);
        Assert.InRange(defaults.LinkResolvePerNetworkPerMinute, 1, 10_000);
        Assert.InRange(defaults.EventsPerNetworkPerMinute, defaults.EventsBurstLimit, 100_000);
    }

    [Theory]
    [InlineData(-1, 600, 6000)]
    [InlineData(600, -1, 6000)]
    [InlineData(600, 1_000_001, 6000)]
    [InlineData(600, 600, -1)]
    [InlineData(600, 600, 50)]
    public void AnUnusableNetworkLimit_IsRefusedAtStartup(int resolvePerMinute, int linkResolvePerMinute, int eventsPerMinute)
    {
        var options = new AttributionRateLimitOptions
        {
            ResolvePerNetworkPerMinute = resolvePerMinute,
            LinkResolvePerNetworkPerMinute = linkResolvePerMinute,
            EventsPerNetworkPerMinute = eventsPerMinute,
        };

        ValidateOptionsResult result = new AttributionOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("PerNetworkPerMinute", result.FailureMessage, StringComparison.Ordinal);
    }

    /// <summary>The SDKs for Android and iOS never make a batch smaller, so an app with a full one could not send anything anymore.</summary>
    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    public void ABurstLimitBelowAFullBatch_IsRefusedAtStartup(int burst, bool starts)
    {
        ValidateOptionsResult result = new AttributionOptionsValidator().Validate(null, new AttributionRateLimitOptions { EventsBurstLimit = burst });

        Assert.Equal(starts, result.Succeeded);
        Assert.Equal(
            starts ? null : "Kyberware:RateLimits:EventsBurstLimit must be between 100 and 100000; it is 99.",
            result.FailureMessage);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ReportedLink Link(string slug) => new("go.example.com", slug);

    private static AttributionRateLimiters Limiters(AttributionRateLimitOptions options, bool withValkey = false) =>
        Limiters(options, withValkey ? MockRedis.Create().Multiplexer : null);

    private static AttributionRateLimiters Limiters(AttributionRateLimitOptions options, IConnectionMultiplexer? redis) => new(
        Options.Create(options),
        redis is null
            ? null
            : new ValkeyRateLimitStore(
                new CryptoTestClock(new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero)),
                NullLogger<ValkeyRateLimitStore>.Instance,
                redis));

    private sealed class CapturingLogger : ILogger<AttributionRateLimiters>
    {
        internal List<(LogLevel Level, int Id, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, eventId.Id, formatter(state, exception)));
    }
}
