using System.Threading.RateLimiting;

using Kyberware.Control.Features.Attribution;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.UnitTests.Crypto;
using Kyberware.UnitTests.Persistence;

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
            Assert.True(await limiters.MayTellAsync(NetworkA, Link("campaign"), exists: true, Ct));
            Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
            Assert.True(await limiters.MayTellAsync(NetworkA, Link($"guess-{i}"), exists: false, Ct));
        }

        // A call that passed the check before the others were charged gets no answer either, whether its slug exists or not.
        Assert.False(await limiters.MayTellAsync(NetworkA, Link("guess-3"), exists: false, Ct));
        Assert.False(await limiters.MayTellAsync(NetworkA, Link("campaign"), exists: true, Ct));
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
            Assert.True(await limiters.MayTellAsync(NetworkA, Link($"guess-{i}"), exists: false, Ct));
            Assert.True(await limiters.MayTellAsync(NetworkA, Link("campaign"), exists: true, Ct));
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
            Assert.True(await limiters.MayTellAsync(NetworkA, Link("deleted"), exists: false, Ct));
            Assert.True(await limiters.MayTellAsync(NetworkB, Link("deleted"), exists: false, Ct));
        }

        // The same slug on another domain is another short link.
        Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
        Assert.True(await limiters.MayTellAsync(NetworkA, new ReportedLink("other.example.com", "deleted"), exists: false, Ct));
        Assert.True(await limiters.IsSlugGuessingBlockedAsync(NetworkA, Ct));
        Assert.False(await limiters.IsSlugGuessingBlockedAsync(NetworkB, Ct));

        // After that, the network learns nothing, also about a slug that it paid for.
        Assert.False(await limiters.MayTellAsync(NetworkA, Link("deleted"), exists: false, Ct));
    }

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
            .. Enumerable.Range(0, 3).Select(i => limiters.MayTellAsync(NetworkA, Link($"guess-{i}"), exists: false, Ct).AsTask()),
            limiters.MayTellAsync(NetworkA, Link("campaign"), exists: true, Ct).AsTask(),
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
}
