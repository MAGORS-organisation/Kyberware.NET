using System.Net;

using Kyberware.Crypto;
using Kyberware.Domain.Crypto;
using Kyberware.Edge.RateLimiting;
using Kyberware.Edge.Telemetry;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The keys of the request limit are fixed: a /24 for IPv4 and a /48 for IPv6, so that one household or one
/// mobile carrier NAT is one bucket rather than one bucket per address. The budget for 404 answers
/// belongs to one address on one host, and the network has one that is five times as large. Both are separate partitions from the
/// budget for successful resolves — and they have to be, because a
/// legitimate campaign spike would otherwise drain the anti-enumeration defence exactly when the
/// service is most worth scanning.
/// </summary>
public sealed class RateLimitPartitionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly EdgeMetrics _metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());

    public void Dispose() => _metrics.Dispose();

    private static IpHasher Hasher() => new(
        "unit-test-ip-hash-secret-0123456789"u8.ToArray(),
        TimeSpan.FromHours(24));

    [Theory]
    [InlineData("203.0.113.42", "203.0.113.0/24")]
    [InlineData("203.0.113.1", "203.0.113.0/24")]
    [InlineData("198.51.100.200", "198.51.100.0/24")]
    public void NetworkKey_IPv4_CollapsesToTheSlashTwentyFour(string address, string expected) =>
        Assert.Equal(expected, EdgeRateLimitPartitions.NetworkKey(Hasher(), IPAddress.Parse(address)));

    [Theory]
    [InlineData("2001:db8:1234:5678::1", "2001:db8:1234::/48")]
    [InlineData("2001:db8:1234:ffff:ffff:ffff:ffff:ffff", "2001:db8:1234::/48")]
    public void NetworkKey_IPv6_CollapsesToTheSlashFortyEight(string address, string expected) =>
        Assert.Equal(expected, EdgeRateLimitPartitions.NetworkKey(Hasher(), IPAddress.Parse(address)));

    [Fact]
    public void NetworkKey_AddressesInOneNetwork_ShareABudget()
    {
        IpHasher hasher = Hasher();

        Assert.Equal(
            EdgeRateLimitPartitions.NetworkKey(hasher, IPAddress.Parse("203.0.113.1")),
            EdgeRateLimitPartitions.NetworkKey(hasher, IPAddress.Parse("203.0.113.250")));

        Assert.NotEqual(
            EdgeRateLimitPartitions.NetworkKey(hasher, IPAddress.Parse("203.0.113.1")),
            EdgeRateLimitPartitions.NetworkKey(hasher, IPAddress.Parse("203.0.114.1")));
    }

    [Fact]
    public void NetworkKey_IPv4MappedToIPv6_IsTheSameBudgetAsThePlainIPv4()
    {
        IpHasher hasher = Hasher();

        // Otherwise a scanner switches to the mapped form and gets a fresh budget.
        Assert.Equal(
            EdgeRateLimitPartitions.NetworkKey(hasher, IPAddress.Parse("203.0.113.42")),
            EdgeRateLimitPartitions.NetworkKey(hasher, IPAddress.Parse("::ffff:203.0.113.42")));
    }

    [Fact]
    public void NetworkKey_NoRemoteAddress_IsOneSharedBucket() =>
        Assert.Equal(
            EdgeRateLimitPartitions.UnknownClientKey,
            EdgeRateLimitPartitions.NetworkKey(Hasher(), address: null));

    [Fact]
    public void AddressKey_IPv6_IsTheSlash64SoOneSubscriberHasOneQrBudget()
    {
        // A /64 is what one connection is handed; per-address keys would be 2^64 budgets.
        Assert.Equal(
            EdgeRateLimitPartitions.AddressKey(IPAddress.Parse("2001:db8:1:2::1")),
            EdgeRateLimitPartitions.AddressKey(IPAddress.Parse("2001:db8:1:2:ffff:ffff:ffff:fffe")));

        Assert.NotEqual(
            EdgeRateLimitPartitions.AddressKey(IPAddress.Parse("2001:db8:1:2::1")),
            EdgeRateLimitPartitions.AddressKey(IPAddress.Parse("2001:db8:1:3::1")));
    }

    [Fact]
    public void AddressKey_IPv4_IsTheExactAddressInEitherSocketFamily()
    {
        Assert.Equal("203.0.113.42", EdgeRateLimitPartitions.AddressKey(IPAddress.Parse("203.0.113.42")));
        Assert.Equal("203.0.113.42", EdgeRateLimitPartitions.AddressKey(IPAddress.Parse("::ffff:203.0.113.42")));
    }

    [Fact]
    public void Partitions_OfDifferentKinds_NeverShareABucket()
    {
        const string key = "203.0.113.0/24";

        var resolve = new EdgeRateLimitPartition(EdgeRateLimitKind.Resolve, key);
        var qr = new EdgeRateLimitPartition(EdgeRateLimitKind.Qr, key);
        var unlimited = new EdgeRateLimitPartition(EdgeRateLimitKind.Unlimited, key);

        Assert.NotEqual(resolve, qr);
        Assert.NotEqual(resolve, unlimited);
        Assert.Equal(resolve, new EdgeRateLimitPartition(EdgeRateLimitKind.Resolve, key));
    }

    [Theory]
    [InlineData("GET", "/abc123", EdgeRateLimitKind.Resolve)]
    [InlineData("HEAD", "/abc123", EdgeRateLimitKind.Resolve)]
    [InlineData("GET", "/abc123/", EdgeRateLimitKind.Resolve)]
    [InlineData("GET", "/abc123/qr", EdgeRateLimitKind.Qr)]
    [InlineData("GET", "/abc123/QR", EdgeRateLimitKind.Qr)]
    [InlineData("POST", "/abc123", EdgeRateLimitKind.Unlimited)]
    [InlineData("POST", "/_dl/consent", EdgeRateLimitKind.Resolve)]
    [InlineData("POST", "/_dl/consent/", EdgeRateLimitKind.Resolve)]
    [InlineData("POST", "/_DL/Consent/", EdgeRateLimitKind.Resolve)]
    [InlineData("POST", "/_dl/consent/more", EdgeRateLimitKind.Unlimited)]
    [InlineData("GET", "/_dl/consent", EdgeRateLimitKind.Unlimited)]
    [InlineData("GET", "/abc123/qr/", EdgeRateLimitKind.Qr)]
    [InlineData("GET", "/", EdgeRateLimitKind.Unlimited)]
    [InlineData("GET", "/.well-known/assetlinks.json", EdgeRateLimitKind.Unlimited)]
    [InlineData("GET", "/healthz", EdgeRateLimitKind.Unlimited)]
    public void Classify_RoutesEachPathToItsOwnBudget(string method, string path, EdgeRateLimitKind expected) =>
        Assert.Equal(expected, EdgeRateLimitPartitions.Classify(method, new PathString(path)));

    /// <summary>
    /// The 404 budget is a token bucket of one address on one host. Draining it puts this address into a shadow ban
    /// there, and nobody else: not its neighbour, not another host, and not the other kind of request.
    /// </summary>
    [Fact]
    public void NotFoundBudget_WhenDrained_ShadowBansOnlyTheAddressOnTheHost()
    {
        NotFoundEnumerationGuard guard = GuardOf(new EdgeTestClock(Now), burst: 5);
        NotFoundSource scanner = Source("203.0.113.7");

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(scanner));
        }

        Assert.Equal(NotFoundVerdict.Exhausted, guard.Register(scanner));
        Assert.True(guard.IsShadowBanned(scanner));

        foreach (NotFoundSource other in (NotFoundSource[])
        [
            Source("203.0.113.8"),
            scanner with { Host = "other.example.com" },
            scanner with { Kind = NotFoundKind.Part },
            scanner with { Kind = NotFoundKind.Script },
        ])
        {
            Assert.False(guard.IsShadowBanned(other));
            Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(other));
        }
    }

    /// <summary>A scanner that changes its address before it empties a budget gets what five addresses get.</summary>
    [Fact]
    public void ANetwork_HasFiveTimesTheBudgetOfAnAddress_AndABanWhenItIsEmpty()
    {
        var clock = new EdgeTestClock(Now);
        NotFoundEnumerationGuard guard = GuardOf(clock, burst: 4, tokensPerPeriod: 2);
        NotFoundSource neighbour = Source("203.0.113.200");
        int address = 0;

        TakeFromNewAddresses(20);
        Assert.False(guard.IsShadowBanned(neighbour));

        clock.Now = Now.AddSeconds(60);
        TakeFromNewAddresses(10);
        Assert.False(guard.IsShadowBanned(neighbour));

        Assert.Equal(NotFoundVerdict.Exhausted, guard.Register(Source("203.0.113.100")));
        Assert.True(guard.IsShadowBanned(neighbour));
        Assert.False(guard.IsShadowBanned(neighbour with { Host = "other.example.com" }));
        Assert.False(guard.IsShadowBanned(neighbour with { Kind = NotFoundKind.Part }));
        Assert.False(guard.IsShadowBanned(Source("198.51.100.1")));

        clock.Now = Now.AddMinutes(16);
        Assert.False(guard.IsShadowBanned(neighbour));
        Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(neighbour));

        void TakeFromNewAddresses(int tokens)
        {
            for (int i = 0; i < tokens; i++)
            {
                Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(Source($"203.0.113.{++address}")));
            }
        }
    }

    /// <summary>Requests that arrive together all pass the question about the ban, so the budget sees each of them.</summary>
    [Fact]
    public void OneAddress_NeverEmptiesTheBudgetOfItsNetwork()
    {
        NotFoundEnumerationGuard guard = GuardOf(new EdgeTestClock(Now), burst: 4);

        for (int i = 0; i < 1_000; i++)
        {
            _ = guard.Register(Source("203.0.113.7"));
        }

        Assert.True(guard.IsShadowBanned(Source("203.0.113.7")));
        Assert.False(guard.IsShadowBanned(Source("203.0.113.8")));
        Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(Source("203.0.113.8")));
    }

    [Fact]
    public void NotFoundBudget_GetsNewTokensAfterEachPeriod()
    {
        var clock = new EdgeTestClock(Now);
        NotFoundEnumerationGuard guard = GuardOf(clock, burst: 4, tokensPerPeriod: 2);
        NotFoundSource source = Source("203.0.113.7");

        Take(4);
        clock.Now = Now.AddSeconds(59);
        Assert.Equal(NotFoundVerdict.Exhausted, guard.Register(source));

        clock.Now = Now.AddSeconds(60);
        Take(2);
        Assert.Equal(NotFoundVerdict.Exhausted, guard.Register(source));

        clock.Now = Now.AddHours(1);
        Take(4);
        Assert.Equal(NotFoundVerdict.Exhausted, guard.Register(source));

        void Take(int tokens)
        {
            for (int i = 0; i < tokens; i++)
            {
                Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(source));
            }
        }
    }

    /// <summary>
    /// README.md says that the rate limits keep an address for one hour at most. So a node forgets it, also when nobody comes
    /// from this address again.
    /// </summary>
    [Fact]
    public void AnAddress_IsForgotten_SomeTimeAfterItsBan()
    {
        var clock = new EdgeTestClock(Now);
        NotFoundEnumerationGuard guard = GuardOf(clock, burst: 1);
        NotFoundSource visitor = Source("198.51.100.7");
        Assert.False(guard.IsShadowBanned(visitor));

        clock.Now = Now.AddMinutes(1);
        Drain(guard, Source("203.0.113.7"));
        clock.Now = Now.AddMinutes(15);
        Assert.False(guard.IsShadowBanned(visitor));
        Assert.True(guard.IsShadowBanned(Source("203.0.113.7")));

        clock.Now = Now.AddMinutes(30);
        Assert.False(guard.IsShadowBanned(visitor));
        Assert.Equal(0, guard.Tracked);
    }

    [Theory]
    [InlineData(null, null, null, null, NotFoundKind.Opened)]
    [InlineData("document", null, null, null, NotFoundKind.Opened)]
    [InlineData("document", null, "none", "?1", NotFoundKind.Opened)]
    [InlineData("document", null, "none", null, NotFoundKind.Opened)]
    [InlineData("document", null, "same-origin", null, NotFoundKind.Opened)]
    [InlineData("document", null, "cross-site", "?1", NotFoundKind.Opened)]
    [InlineData("document", null, "same-site", "?1", NotFoundKind.Opened)]
    [InlineData("document", null, "cross-site", null, NotFoundKind.Script)]
    [InlineData("document", null, "same-site", null, NotFoundKind.Script)]
    [InlineData("document", null, "cross-site", "?0", NotFoundKind.Script)]
    [InlineData("image", null, null, null, NotFoundKind.Part)]
    [InlineData("image", null, "cross-site", null, NotFoundKind.Part)]
    [InlineData("iframe", null, "cross-site", "?1", NotFoundKind.Part)]
    [InlineData("empty", null, null, null, NotFoundKind.Part)]
    [InlineData("", null, null, null, NotFoundKind.Part)]
    [InlineData("document", "prefetch", "cross-site", null, NotFoundKind.Part)]
    [InlineData("document", "prefetch;prerender", null, null, NotFoundKind.Part)]
    [InlineData(null, "prefetch", null, null, NotFoundKind.Part)]
    public void ASource_KnowsWhetherSomebodyOpenedTheAddress(
        string? destination, string? purpose, string? site, string? user, NotFoundKind kind)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("Go.Example.com", 8080);
        context.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:1:2::7");

        foreach ((string name, string? value) in (ReadOnlySpan<(string, string?)>)
        [
            ("Sec-Fetch-Dest", destination),
            ("Sec-Purpose", purpose),
            ("Sec-Fetch-Site", site),
            ("Sec-Fetch-User", user),
        ])
        {
            if (value is not null)
            {
                context.Request.Headers[name] = value;
            }
        }

        Assert.True(NotFoundSource.TryRead(context, "2001:db8:1::/48", out NotFoundSource source));
        Assert.Equal(new NotFoundSource("2001:db8:1::/48", "2001:db8:1:2::/64", "go.example.com", kind), source);
    }

    /// <summary>Visitors choose the addresses and the hosts, so their number must not decide about the memory.</summary>
    [Fact]
    public void NotFoundBudget_WithMoreSourcesThanItsCapacity_StillCountsTheNextOne()
    {
        NotFoundEnumerationGuard guard = GuardOf(new EdgeTestClock(Now), burst: 2, capacity: 64);

        for (int i = 0; i < 1_000; i++)
        {
            Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(Source("203.0.113.7") with { Host = $"h{i}.example.com" }));
            Assert.InRange(guard.TrackedBudgets, 1, 64);
        }

        Drain(guard, Source("203.0.113.8"));
    }

    [Fact]
    public void ShadowBan_ExpiresWithTheConfiguredWindow()
    {
        var options = new EdgeRateLimitOptions
        {
            NotFound = new NotFoundRateLimitOptions
            {
                TokensPerPeriod = 1,
                Burst = 1,
                ReplenishmentPeriodSeconds = 60,
                ShadowBanMinutes = 15,
            },
        };

        var clock = new EdgeTestClock(Now);

        var guard = new NotFoundEnumerationGuard(
            Options.Create(options),
            clock,
            _metrics,
            NullLogger<NotFoundEnumerationGuard>.Instance);

        NotFoundSource scanner = Source("203.0.113.7");

        Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(scanner));
        Assert.Equal(NotFoundVerdict.Exhausted, guard.Register(scanner));

        Assert.Equal(TimeSpan.FromMinutes(15), guard.ShadowBanWindow);
        Assert.True(guard.IsShadowBanned(scanner));

        clock.Now = Now.AddMinutes(14);
        Assert.True(guard.IsShadowBanned(scanner));

        clock.Now = Now.AddMinutes(16);
        Assert.False(guard.IsShadowBanned(scanner));
    }

    [Fact]
    public void NotFoundBudget_WithoutASource_IsNotCharged()
    {
        var guard = new NotFoundEnumerationGuard(
            Options.Create(new EdgeRateLimitOptions()),
            new EdgeTestClock(Now),
            _metrics,
            NullLogger<NotFoundEnumerationGuard>.Instance);

        Assert.Equal(NotFoundVerdict.WithinBudget, guard.Register(default));
        Assert.False(guard.IsShadowBanned(default));
    }

    [Fact]
    public void NotFoundDefaults_MatchTheDocumentedValues()
    {
        var defaults = new NotFoundRateLimitOptions();

        // The defaults: 20 per minute, burst 40, 15 minute shadow ban. The resolve budget is 600 per minute,
        // an order of magnitude larger, which is exactly why the two must not share a bucket.
        Assert.Equal(20, defaults.TokensPerPeriod);
        Assert.Equal(40, defaults.Burst);
        Assert.Equal(60, defaults.ReplenishmentPeriodSeconds);
        Assert.Equal(15, defaults.ShadowBanMinutes);

        var resolve = new ResolveRateLimitOptions();

        Assert.Equal(600, resolve.PermitsPerWindow);
        Assert.Equal(60, resolve.WindowSeconds);
        Assert.Equal(30, new QrRateLimitOptions().PermitsPerWindow);
    }

    [Fact]
    public void NotFoundBudget_WhenCapacityReached_EvictsEarliestExpiringAndRetainsActiveBans()
    {
        var options = new EdgeRateLimitOptions
        {
            NotFound = new NotFoundRateLimitOptions
            {
                TokensPerPeriod = 1,
                Burst = 1,
                ReplenishmentPeriodSeconds = 60,
                ShadowBanMinutes = 15,
                TrackedPrefixCapacity = 2,
            },
        };

        var clock = new EdgeTestClock(Now);
        var guard = new NotFoundEnumerationGuard(
            Options.Create(options),
            clock,
            _metrics,
            NullLogger<NotFoundEnumerationGuard>.Instance);

        Drain(guard, Source("198.51.100.7"));
        clock.Now = clock.Now.AddMinutes(1);
        Drain(guard, Source("198.51.101.7"));
        clock.Now = clock.Now.AddMinutes(1);
        Drain(guard, Source("198.51.102.7"));

        // Oldest expiring ban is evicted to stay within capacity, while active newer bans stay enforced.
        Assert.False(guard.IsShadowBanned(Source("198.51.100.7")));
        Assert.True(guard.IsShadowBanned(Source("198.51.101.7")));
        Assert.True(guard.IsShadowBanned(Source("198.51.102.7")));
    }

    private static void Drain(NotFoundEnumerationGuard guard, NotFoundSource source)
    {
        int left = 100;

        while (guard.Register(source) == NotFoundVerdict.WithinBudget)
        {
            Assert.True(left-- > 0, "The budget never ends.");
        }
    }

    /// <summary>A visitor who opens a short link of <c>go.example.com</c>.</summary>
    private static NotFoundSource Source(string address) => new(
        EdgeRateLimitPartitions.NetworkKey(Hasher(), IPAddress.Parse(address)), address, "go.example.com", NotFoundKind.Opened);

    private NotFoundEnumerationGuard GuardOf(EdgeTestClock clock, int burst, int tokensPerPeriod = 1, int capacity = 50_000) => new(
        Options.Create(new EdgeRateLimitOptions
        {
            NotFound = new NotFoundRateLimitOptions
            {
                TokensPerPeriod = tokensPerPeriod,
                Burst = burst,
                ReplenishmentPeriodSeconds = 60,
                ShadowBanMinutes = 15,
                TrackedPrefixCapacity = capacity,
            },
        }),
        clock,
        _metrics,
        NullLogger<NotFoundEnumerationGuard>.Instance);
}
