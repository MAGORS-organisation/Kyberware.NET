using System.Net;
using System.Threading.RateLimiting;

using Kyberware.Crypto;
using Kyberware.Edge.RateLimiting;
using Kyberware.Edge.Telemetry;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.UnitTests.Crypto;
using Kyberware.UnitTests.Persistence;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using StackExchange.Redis;

using Xunit;

using MockRedis = Kyberware.UnitTests.Persistence.ValkeyRateLimitStoreTests.MockRedis;
using MockRedisState = Kyberware.UnitTests.Persistence.ValkeyRateLimitStoreTests.MockRedisState;

namespace Kyberware.UnitTests.Edge;

/// <summary>All edge nodes together permit what the operator configured, and not that much for each of them.</summary>
public sealed class EdgeRequestLimiterTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly NotFoundSource Visitor = new("203.0.113.0/24", "203.0.113.42", "go.example.com", NotFoundKind.Opened);
    private readonly EdgeMetrics _metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());

    public void Dispose() => _metrics.Dispose();

    [Theory]
    [InlineData("/ab3xk9pq")]
    [InlineData("/ab3xk9pq/qr")]
    public async Task ThreeReplicas_PermitTheConfiguredLimitTogether(string path)
    {
        (IConnectionMultiplexer redis, _) = MockRedis.Create();
        using EdgeRequestLimiter first = Limiter(redis), second = Limiter(redis), third = Limiter(redis);
        int permitted = 0;

        for (int i = 0; i < 40; i++)
        {
            foreach (EdgeRequestLimiter replica in (EdgeRequestLimiter[])[first, second, third])
            {
                using RateLimitLease lease = await AskAsMiddlewareAsync(replica, Request(path));
                permitted += lease.IsAcquired ? 1 : 0;
            }
        }

        Assert.Equal(10, permitted);
    }

    [Fact]
    public async Task ARefusal_SaysWhenToTryAgain()
    {
        (IConnectionMultiplexer redis, _) = MockRedis.Create();
        using EdgeRequestLimiter limiter = Limiter(redis);

        for (int i = 0; i < 10; i++)
        {
            (await AskAsMiddlewareAsync(limiter, Request("/ab3xk9pq"))).Dispose();
        }

        using RateLimitLease refused = await AskAsMiddlewareAsync(limiter, Request("/ab3xk9pq"));

        Assert.False(refused.IsAcquired);
        Assert.True(refused.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan wait));
        Assert.Equal(TimeSpan.FromSeconds(5), wait);
    }

    [Fact]
    public async Task WithoutValkey_EachReplicaCountsForItself()
    {
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        state.ExceptionToThrow = new TimeoutException("Valkey hangs.");
        using EdgeRequestLimiter limiter = Limiter(redis);
        int permitted = 0;

        for (int i = 0; i < 30; i++)
        {
            using RateLimitLease lease = await AskAsMiddlewareAsync(limiter, Request("/ab3xk9pq"));
            permitted += lease.IsAcquired ? 1 : 0;
        }

        Assert.Equal(10, permitted);
    }

    [Theory]
    [InlineData("/healthz")]
    [InlineData("/.well-known/apple-app-site-association")]
    public async Task AProbe_IsNeverLimited_AndNeverAsksValkey(string path)
    {
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        using EdgeRequestLimiter limiter = Limiter(redis);

        for (int i = 0; i < 100; i++)
        {
            using RateLimitLease lease = await AskAsMiddlewareAsync(limiter, Request(path));
            Assert.True(lease.IsAcquired);
        }

        Assert.Equal(0, state.Calls);
    }

    [Theory]
    [InlineData("GET", "/ab3xk9pq")]
    [InlineData("HEAD", "/ab3xk9pq")]
    [InlineData("POST", "/_dl/consent")]
    [InlineData("POST", "/_dl/consent/")]
    public async Task AVisit_AsksForTheBanAndForTheLimit_BeforeItWaits(string method, string path)
    {
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        state.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ValkeyRateLimitStore store = Store(redis);
        NotFoundEnumerationGuard guard = Guard(store);
        using EdgeRequestLimiter limiter = Limiter(store, guard);
        HttpContext request = Request(path, method);

        ValueTask<RateLimitLease> limit = limiter.AcquireAsync(request, 1, TestContext.Current.CancellationToken);

        Assert.False(limit.IsCompleted);
        Assert.Equal(2, state.Calls);

        state.Hold.SetResult();
        Assert.True((await limit).IsAcquired);
        Assert.False(await guard.IsShadowBannedAsync(request, Visitor, TestContext.Current.CancellationToken));
        Assert.Equal(2, state.Calls);
    }

    /// <summary>The route of a QR code never reads the ban, so the question would only cost Valkey a command.</summary>
    [Fact]
    public async Task AQrCode_AsksOnlyForItsLimit()
    {
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        using EdgeRequestLimiter limiter = Limiter(redis);

        using RateLimitLease lease = await AskAsMiddlewareAsync(limiter, Request("/ab3xk9pq/qr"));

        Assert.True(lease.IsAcquired);
        Assert.Equal(1, state.Calls);
    }

    [Fact]
    public async Task ABanOfAnotherReplica_IsFoundWithTheStartedQuestion()
    {
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        ValkeyRateLimitStore store = Store(redis);
        NotFoundEnumerationGuard other = Guard(store);

        while (await other.RegisterAsync(Visitor, TestContext.Current.CancellationToken) == NotFoundVerdict.WithinBudget)
        {
        }

        NotFoundEnumerationGuard guard = Guard(store);
        using EdgeRequestLimiter limiter = Limiter(store, guard);
        HttpContext request = Request("/ab3xk9pq");

        (await AskAsMiddlewareAsync(limiter, request)).Dispose();
        int calls = state.Calls;

        Assert.True(await guard.IsShadowBannedAsync(request, Visitor, TestContext.Current.CancellationToken));
        Assert.Equal(calls, state.Calls);
    }

    /// <summary>The two questions of <c>RateLimitingMiddleware</c>, in its order.</summary>
    private static async Task<RateLimitLease> AskAsMiddlewareAsync(EdgeRequestLimiter limiter, HttpContext request)
    {
        RateLimitLease first = limiter.AttemptAcquire(request);

        if (first.IsAcquired)
        {
            return first;
        }

        first.Dispose();

        return await limiter.AcquireAsync(request, 1, TestContext.Current.CancellationToken);
    }

    private EdgeRequestLimiter Limiter(IConnectionMultiplexer redis)
    {
        ValkeyRateLimitStore store = Store(redis);

        return Limiter(store, Guard(store));
    }

    private static EdgeRequestLimiter Limiter(ValkeyRateLimitStore store, NotFoundEnumerationGuard guard) => new(
        new EdgeRateLimitOptions
        {
            Resolve = new ResolveRateLimitOptions { PermitsPerWindow = 10 },
            Qr = new QrRateLimitOptions { PermitsPerWindow = 10 },
        },
        new IpHasher("unit-test-ip-hash-secret-0123456789"u8.ToArray(), TimeSpan.FromHours(24)),
        guard,
        store);

    private NotFoundEnumerationGuard Guard(ValkeyRateLimitStore store) => new(
        Options.Create(new EdgeRateLimitOptions()),
        new CryptoTestClock(Now),
        _metrics,
        NullLogger<NotFoundEnumerationGuard>.Instance,
        store);

    private static ValkeyRateLimitStore Store(IConnectionMultiplexer redis) =>
        new(new CryptoTestClock(Now), NullLogger<ValkeyRateLimitStore>.Instance, redis);

    private static DefaultHttpContext Request(string path, string method = "GET")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Host = new HostString("go.example.com");
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.42");

        return context;
    }
}
