using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Threading.RateLimiting;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Identity;
using Kyberware.Edge.RateLimiting;
using Kyberware.Edge.Telemetry;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.UnitTests.Crypto;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using StackExchange.Redis;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// Distributed Valkey rate limiting &amp; 404 shadow bans (<see cref="ValkeyRateLimitStore"/>), plus
/// automatic in-memory fallback when Valkey is null or throws transient errors.
/// </summary>
public sealed class ValkeyRateLimitStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task NullMultiplexer_ReportsUnavailableAndFallsBackToInProcess()
    {
        var clock = new CryptoTestClock(Now);
        var store = new ValkeyRateLimitStore(clock, NullLogger<ValkeyRateLimitStore>.Instance, redis: null);

        Assert.False(store.IsAvailable);
        Assert.Null(await store.TryAcquireSlidingWindowAsync("edge:resolve:test", 10, TimeSpan.FromMinutes(1), 6, 1, TestContext.Current.CancellationToken));
        Assert.Null(await store.IsBannedAsync("nf:test", "a", TestContext.Current.CancellationToken));

        using var authLimiter = new KyberwareAuthAttemptLimiter(
            Options.Create(new KyberwareRateLimitOptions { AuthAttemptBurst = 1, AuthAttemptsPerMinute = 1 }),
            clock,
            store);

        Assert.True(await authLimiter.TryAcquireAsync("198.51.100.0/24", "kyberware_a", TestContext.Current.CancellationToken));
        Assert.False(await authLimiter.TryAcquireAsync("198.51.100.0/24", "kyberware_a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ValkeyFailure_TripsCircuitBreakerBackoffAndRecoversAfterFiveSeconds()
    {
        var clock = new CryptoTestClock(Now);
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        var store = new ValkeyRateLimitStore(clock, NullLogger<ValkeyRateLimitStore>.Instance, redis);

        state.ExceptionToThrow = new TimeoutException("Valkey timed out.");
        Assert.Null(await store.TryAcquireFixedWindowAsync("attr:ccf:k1", 5, TimeSpan.FromMinutes(1), 1, TestContext.Current.CancellationToken));
        Assert.False(store.IsAvailable);

        int callsAtTrip = state.Calls;
        // Subsequent call during 5-second backoff skips Valkey immediately.
        Assert.Null(await store.TryAcquireFixedWindowAsync("attr:ccf:k1", 5, TimeSpan.FromMinutes(1), 1, TestContext.Current.CancellationToken));
        Assert.Equal(callsAtTrip, state.Calls);

        state.ExceptionToThrow = null;
        clock.Now = Now.AddSeconds(5);
        Assert.True(store.IsAvailable);

        ValkeyRateLimitDecision? decision = await store.TryAcquireFixedWindowAsync("attr:ccf:k1", 5, TimeSpan.FromMinutes(1), 1, TestContext.Current.CancellationToken);
        Assert.NotNull(decision);
        Assert.True(decision.Value.IsAcquired);
        Assert.Equal(callsAtTrip + 1, state.Calls);
    }

    /// <summary>A busy node has hundreds of requests that wait for the same Valkey.</summary>
    [Fact]
    public async Task RequestsThatFailTogether_WriteOneWarning()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        CryptoTestClock clock = new(Now);
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        CountingLogger log = new();
        ValkeyRateLimitStore store = new(clock, log, redis);
        state.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        state.ExceptionToThrow = new TimeoutException("Valkey hangs.");

        Task<bool?>[] questions = [.. Enumerable.Range(0, 100).Select(i => store.IsBannedAsync($"nf:{i}", "a", ct).AsTask())];
        state.Hold.SetResult();
        Assert.All(await Task.WhenAll(questions), static answer => Assert.Null(answer));
        Assert.Equal(1, log.Lines);

        // The next failure is news again.
        clock.Now = Now.AddSeconds(5);
        Assert.Null(await store.IsBannedAsync("nf:later", "a", ct));
        Assert.Equal(2, log.Lines);
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(TaskCanceledException))]
    public async Task AConnectionThatTheClientGivesUp_IsAFailureOfValkey_AndNotOfTheRequest(Type failure)
    {
        // The client closes a connection that does not answer, and the commands in it end with one of these. Every
        // redirect asks whether its network is banned, so a visitor got a 500.
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        state.ExceptionToThrow = (Exception)Activator.CreateInstance(failure)!;
        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.Null(await Store().IsBannedAsync("nf:test", "a", ct));
        Assert.Null(await Store().GetCounterAsync("nf:test", ct));
        Assert.Null(await Store().TryAcquireTokenBucketAsync("nf:test", 2, 2, TimeSpan.FromMinutes(1), 1, ct));
        Assert.Null(await Store().TryAcquireOrBanAsync("nf:test", "a", 2, 2, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(15), 5, ct));

        ValkeyRateLimitStore store = Store();
        _ = await store.IsBannedAsync("nf:test", "a", ct);
        Assert.False(store.IsAvailable);

        // A new one each time, because a store that failed does not ask Valkey again for five seconds.
        ValkeyRateLimitStore Store() => new(new CryptoTestClock(Now), NullLogger<ValkeyRateLimitStore>.Instance, redis);
    }

    /// <summary>
    /// The client of the control plane waits 5 s for an answer. A request must not wait for that long only to be counted.
    /// </summary>
    [Fact]
    public async Task AQuestionThatGetsNoAnswer_EndsSoon_AndTheLocalCountersTakeOver()
    {
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        state.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken ct = TestContext.Current.CancellationToken;
        ValkeyRateLimitStore[] stores = [Store(), Store(), Store(), Store(), Store()];

        Task all = Task.WhenAll(
            IsNullAsync(stores[0].TryAcquireSlidingWindowAsync("edge:resolve:test", 10, TimeSpan.FromMinutes(1), 6, 1, ct)),
            IsNullAsync(stores[1].TryAcquireTokenBucketAsync("nf:test", 2, 2, TimeSpan.FromMinutes(1), 1, ct)),
            IsNullAsync(stores[2].GetCounterAsync("attr:ccf:test", ct)),
            IsNullAsync(stores[3].IsBannedAsync("nf:test", "a", ct)),
            IsNullAsync(stores[4].TryAcquireOrBanAsync("nf:test", "a", 2, 2, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(15), 5, ct)));

        // The limit is 0.5 s. The rest is for a slow test machine.
        await all.WaitAsync(TimeSpan.FromSeconds(4), ct);
        Assert.All(stores, static store => Assert.False(store.IsAvailable));

        ValkeyRateLimitStore Store() => new(new CryptoTestClock(Now), NullLogger<ValkeyRateLimitStore>.Instance, redis);

        static async Task IsNullAsync<T>(ValueTask<T?> question)
            where T : struct => Assert.Null(await question);
    }

    [Fact]
    public async Task NotFoundEnumerationGuard_SharesTokenBucketAndShadowBanAcrossReplicas()
    {
        var clock = new CryptoTestClock(Now);
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        var store = new ValkeyRateLimitStore(clock, NullLogger<ValkeyRateLimitStore>.Instance, redis);

        IOptions<EdgeRateLimitOptions> options = Options.Create(new EdgeRateLimitOptions
        {
            NotFound = new NotFoundRateLimitOptions
            {
                Burst = 2,
                TokensPerPeriod = 2,
                ReplenishmentPeriodSeconds = 60,
                ShadowBanMinutes = 15,
            },
        });

        using var metrics = new EdgeMetrics(meterFactory: null, new DomainVerificationFailureRegistry());
        var replica1 = new NotFoundEnumerationGuard(options, clock, metrics, NullLogger<NotFoundEnumerationGuard>.Instance, store);
        var replica2 = new NotFoundEnumerationGuard(options, clock, metrics, NullLogger<NotFoundEnumerationGuard>.Instance, store);
        var replica3 = new NotFoundEnumerationGuard(options, clock, metrics, NullLogger<NotFoundEnumerationGuard>.Instance, store);

        NotFoundSource attacker = new("203.0.113.0/24", "203.0.113.7", "go.example.com", IsNavigation: true);

        // Split 404 misses across two replicas.
        Assert.Equal(NotFoundVerdict.WithinBudget, await replica1.RegisterAsync(attacker, TestContext.Current.CancellationToken));
        Assert.Equal(NotFoundVerdict.WithinBudget, await replica2.RegisterAsync(attacker, TestContext.Current.CancellationToken));
        // 3rd request drains distributed bucket on replica1 and writes Valkey shadow ban.
        Assert.Equal(NotFoundVerdict.Exhausted, await replica1.RegisterAsync(attacker, TestContext.Current.CancellationToken));

        // Replica2 immediately sees the distributed ban in Valkey.
        Assert.True(await replica2.IsShadowBannedAsync(new DefaultHttpContext(), attacker, TestContext.Current.CancellationToken));
        Assert.False(await replica2.IsShadowBannedAsync(new DefaultHttpContext(), attacker with { Address = "203.0.113.8" }, TestContext.Current.CancellationToken));

        // The key in Valkey ends after 15 minutes, and the ban ends with it on each replica, also on one that first saw it shortly before.
        clock.Now = Now.AddMinutes(14);
        Assert.True(await replica3.IsShadowBannedAsync(new DefaultHttpContext(), attacker, TestContext.Current.CancellationToken));
        clock.Now = Now.AddMinutes(15);
        state.Strings.Clear();

        foreach (NotFoundEnumerationGuard replica in new[] { replica1, replica2, replica3 })
        {
            Assert.False(await replica.IsShadowBannedAsync(new DefaultHttpContext(), attacker, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task AuthAttemptLimiter_SharesBudgetAcrossInstancesAndFallsBackOnError()
    {
        var clock = new CryptoTestClock(Now);
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        var store = new ValkeyRateLimitStore(clock, NullLogger<ValkeyRateLimitStore>.Instance, redis);
        IOptions<KyberwareRateLimitOptions> options = Options.Create(new KyberwareRateLimitOptions
        {
            AuthAttemptBurst = 2,
            AuthAttemptsPerMinute = 2,
        });

        using var control1 = new KyberwareAuthAttemptLimiter(options, clock, store);
        using var control2 = new KyberwareAuthAttemptLimiter(options, clock, store);

        Assert.True(await control1.TryAcquireAsync("198.51.100.0/24", "kyberware_shared", TestContext.Current.CancellationToken));
        Assert.True(await control2.TryAcquireAsync("198.51.100.0/24", "kyberware_shared", TestContext.Current.CancellationToken));
        Assert.False(await control1.TryAcquireAsync("198.51.100.0/24", "kyberware_shared", TestContext.Current.CancellationToken));

        // When Valkey errors, falls back cleanly to local limiter without rejecting everything.
        state.ExceptionToThrow = new TimeoutException("boom");
        Assert.True(await control1.TryAcquireAsync("198.51.100.0/24", "kyberware_shared", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AttributionRateLimiters_ShareClaimCodeFailuresAcrossInstancesAndFallbackOnError()
    {
        var clock = new CryptoTestClock(Now);
        (IConnectionMultiplexer redis, MockRedisState state) = MockRedis.Create();
        var store = new ValkeyRateLimitStore(clock, NullLogger<ValkeyRateLimitStore>.Instance, redis);
        IOptions<AttributionRateLimitOptions> options = Options.Create(new AttributionRateLimitOptions
        {
            ClaimCodeFailurePermitLimit = 2,
            ClaimCodeFailureWindowSeconds = 60,
        });

        using var attr1 = new AttributionRateLimiters(options, store);
        using var attr2 = new AttributionRateLimiters(options, store);

        string callerKey = "tenantA|203.0.113.0/24";
        await attr1.RegisterClaimCodeFailureAsync(callerKey, TestContext.Current.CancellationToken);
        Assert.False(await attr2.IsClaimCodeGuessingBlockedAsync(callerKey, TestContext.Current.CancellationToken));

        await attr2.RegisterClaimCodeFailureAsync(callerKey, TestContext.Current.CancellationToken);
        Assert.True(await attr1.IsClaimCodeGuessingBlockedAsync(callerKey, TestContext.Current.CancellationToken));

        // Lease retry-after metadata stays intact on refused fixed window when distributed.
        using var attrResolve = new AttributionRateLimiters(
            Options.Create(new AttributionRateLimitOptions { ResolvePermitLimit = 1, ResolveWindowMinutes = 10 }),
            store);

        using RateLimitLease lease1 = await attrResolve.AcquireResolveAsync("inst-1", TestContext.Current.CancellationToken);
        Assert.True(lease1.IsAcquired);
        using RateLimitLease lease2 = await attrResolve.AcquireResolveAsync("inst-1", TestContext.Current.CancellationToken);
        Assert.False(lease2.IsAcquired);
        Assert.NotNull(AttributionRateLimiters.RetryAfter(lease2));

        // Fallback works seamlessly if Valkey fails.
        state.ExceptionToThrow = new TimeoutException("Valkey unreachable");
        using RateLimitLease fallbackLease = await attrResolve.AcquireResolveAsync("inst-2", TestContext.Current.CancellationToken);
        Assert.True(fallbackLease.IsAcquired);
    }

    [Fact]
    public async Task ValkeyBackedLimiter_ReportsHowLongItHasBeenIdle_SoThatItsPartitionCanBeEvicted()
    {
        // A partitioned limiter evicts a partition whose limiter reports an idle duration. While
        // Valkey answers, the state lives there; a limiter that reported no idle time at all would
        // keep one object per install_id or network for the life of the process.
        var clock = new CryptoTestClock(Now);
        (IConnectionMultiplexer redis, _) = MockRedis.Create();
        var store = new ValkeyRateLimitStore(clock, NullLogger<ValkeyRateLimitStore>.Instance, redis);
        using ValkeyBackedRateLimiter limiter = ValkeyBackedRateLimiter.FixedWindow("idle-test", 5, TimeSpan.FromMinutes(1), store);

        using RateLimitLease lease = await limiter.AcquireAsync(1, TestContext.Current.CancellationToken);

        Assert.True(lease.IsAcquired);
        Assert.NotNull(limiter.IdleDuration);
        Assert.True(limiter.IdleDuration < TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.28.0.5", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::5", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:10.1.2.3", false)]
    public void NetworkLimits_ApplyOnlyToPublicCallerAddresses(string address, bool limited) =>
        // A private or loopback address is a proxy whose forwarded headers are not trusted; charging
        // it would put every client of the deployment into one budget.
        Assert.Equal(limited, AttributionRateLimiters.LimitsNetworkOf(System.Net.IPAddress.Parse(address)));

    [Fact]
    public void NetworkLimits_ApplyToARequestWithoutAnAddress() =>
        Assert.True(AttributionRateLimiters.LimitsNetworkOf(null));

    private sealed class CountingLogger : ILogger<ValkeyRateLimitStore>
    {
        private int _lines;

        internal int Lines => Volatile.Read(ref _lines);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Interlocked.Increment(ref _lines);
    }

    public sealed class MockRedisState
    {
        private int _calls;

        public bool IsConnected { get; set; } = true;
        public int Calls => Volatile.Read(ref _calls);
        public Exception? ExceptionToThrow { get; set; }

        /// <summary>When it is set, no answer comes before it completes.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public ConcurrentDictionary<string, long> Counters { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, HashSet<string>> Sets { get; } = new(StringComparer.Ordinal);

        public int NextCall() => Interlocked.Increment(ref _calls);
    }

    internal static class MockRedis
    {
        public static (IConnectionMultiplexer Multiplexer, MockRedisState State) Create()
        {
            var state = new MockRedisState();
            IDatabase db = DispatchProxy.Create<IDatabase, MockDatabaseProxy>();
            ((MockDatabaseProxy)(object)db).State = state;

            IConnectionMultiplexer mux = DispatchProxy.Create<IConnectionMultiplexer, MockMultiplexerProxy>();
            var muxProxy = (MockMultiplexerProxy)(object)mux;
            muxProxy.State = state;
            muxProxy.Database = db;

            return (mux, state);
        }
    }

    public class MockMultiplexerProxy : DispatchProxy
    {
        public MockRedisState State { get; set; } = null!;
        public IDatabase Database { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                "get_IsConnected" => State.IsConnected,
                "GetDatabase" => Database,
                _ => throw new NotImplementedException(targetMethod?.Name),
            };
    }

    public class MockDatabaseProxy : DispatchProxy
    {
        public MockRedisState State { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            State.NextCall();
            object? answer = Answer(targetMethod, args);

            return (State.Hold, answer) switch
            {
                ({ } hold, Task<RedisResult> result) => LaterAsync(hold.Task, result),
                ({ } hold, Task<RedisValue> value) => LaterAsync(hold.Task, value),
                ({ } hold, Task<RedisValue[]> values) => LaterAsync(hold.Task, values),
                _ => answer,
            };
        }

        private static async Task<T> LaterAsync<T>(Task hold, Task<T> answer)
        {
            await hold;

            return await answer;
        }

        private object? Answer(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDatabase.ScriptEvaluateAsync) && args is { Length: >= 3 })
            {
                if (State.ExceptionToThrow is not null)
                {
                    return Task.FromException<RedisResult>(State.ExceptionToThrow);
                }

                string script = (string)args[0]!;
                RedisKey[] keys = (RedisKey[])args[1]!;
                RedisValue[] values = (RedisValue[])args[2]!;
                string key = keys[0].ToString();

                // Both FixedWindow/TokenBucket track remaining vs limit simply here for deterministic unit assertions:
                if (script.Contains("HMGET", StringComparison.Ordinal))
                {
                    // TokenBucket: ARGV[1]=burst, ARGV[4]=cost
                    long burst = (long)values[0];
                    long cost = (long)values[3];
                    long currentTokens = State.Counters.GetOrAdd(key, burst);
                    if (currentTokens < cost && script.Contains("ZADD", StringComparison.Ordinal))
                    {
                        // Budget or ban: KEYS[2]=ban, KEYS[3]=banned members, KEYS[4]=ban of the group, ARGV[6]=members, ARGV[7]=member
                        HashSet<string> banned = State.Sets.GetOrAdd(keys[2].ToString(), static _ => new(StringComparer.Ordinal));
                        State.Strings[keys[1].ToString()] = "1";
                        bool isGroupBanned;

                        lock (banned)
                        {
                            _ = banned.Add(values[6].ToString());
                            isGroupBanned = banned.Count >= (long)values[5];
                        }

                        if (isGroupBanned)
                        {
                            State.Strings[keys[3].ToString()] = "1";
                        }

                        return Task.FromResult(BudgetResult(isAcquired: false, isGroupBanned));
                    }

                    if (currentTokens < cost)
                    {
                        return Task.FromResult(DecisionResult(0, currentTokens, 1000));
                    }

                    long next = State.Counters.AddOrUpdate(key, burst - cost, (_, old) => old - cost);
                    if (next < 0)
                    {
                        return Task.FromResult(DecisionResult(0, 0, 1000));
                    }

                    return Task.FromResult(script.Contains("ZADD", StringComparison.Ordinal)
                        ? BudgetResult(isAcquired: true, isGroupBanned: false)
                        : DecisionResult(1, next, 0));
                }

                long limit = (long)values[0];

                if (script.Contains("SADD", StringComparison.Ordinal))
                {
                    // Distinct values: ARGV[1]=limit, ARGV[3]=value
                    HashSet<string> named = State.Sets.GetOrAdd(key, static _ => new(StringComparer.Ordinal));

                    lock (named)
                    {
                        bool hasRoom = named.Count < limit;

                        if (hasRoom && values[2].HasValue && !values[2].IsNullOrEmpty)
                        {
                            _ = named.Add(values[2].ToString());
                        }

                        return Task.FromResult(DecisionResult(hasRoom ? 1 : 0, limit - named.Count, 5000));
                    }
                }

                // FixedWindow & SlidingWindow: ARGV[1]=limit, ARGV[last]=cost
                long windowCost = (long)values[^1];
                long current = State.Counters.GetOrAdd(key, 0L);
                if (current + windowCost > limit)
                {
                    return Task.FromResult(DecisionResult(0, Math.Max(0, limit - current), 5000));
                }

                long updated = State.Counters.AddOrUpdate(key, windowCost, (_, old) => old + windowCost);
                State.Strings[key] = updated.ToString(CultureInfo.InvariantCulture);
                return Task.FromResult(DecisionResult(1, Math.Max(0, limit - updated), 5000));
            }

            if (targetMethod?.Name == nameof(IDatabase.StringGetAsync) && args is [RedisKey[] names, ..])
            {
                return State.ExceptionToThrow is { } failure
                    ? Task.FromException<RedisValue[]>(failure)
                    : Task.FromResult(Array.ConvertAll(
                        names, name => State.Strings.TryGetValue(name.ToString(), out string? stored) ? (RedisValue)stored : RedisValue.Null));
            }

            if (targetMethod?.Name == nameof(IDatabase.StringGetAsync) && args is { Length: >= 1 })
            {
                if (State.ExceptionToThrow is not null)
                {
                    return Task.FromException<RedisValue>(State.ExceptionToThrow);
                }

                string key = ((RedisKey)args[0]!).ToString();
                if (State.Strings.TryGetValue(key, out string? v))
                {
                    return Task.FromResult((RedisValue)v);
                }

                return Task.FromResult(RedisValue.Null);
            }

            throw new NotImplementedException(targetMethod?.Name);
        }

        private static RedisResult BudgetResult(bool isAcquired, bool isGroupBanned) =>
            RedisResult.Create([
                RedisResult.Create((RedisValue)(isAcquired ? 1 : 0)),
                RedisResult.Create((RedisValue)(isGroupBanned ? 1 : 0)),
            ]);

        private static RedisResult DecisionResult(long allowed, long remaining, long retryMs) =>
            RedisResult.Create([
                RedisResult.Create((RedisValue)allowed),
                RedisResult.Create((RedisValue)remaining),
                RedisResult.Create((RedisValue)retryMs),
            ]);
    }
}
