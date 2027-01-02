using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using NSubstitute;

using StackExchange.Redis;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Hardening checks for <see cref="KyberwareCredentialCache"/> and
/// <see cref="CredentialCacheInvalidationSubscriber"/>: expiry capping, immediate
/// key/tenant/app revocation, generation fencing against verification races, and pub/sub parsing.
/// </summary>
public sealed class CredentialCacheTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Set_CredentialAlreadyExpired_IsNotCached()
    {
        var clock = new ControlTestClock(Now);
        using KyberwareCredentialCache cache = CreateCache(clock);

        cache.Set("api", "secret-key", "cached", Guid.NewGuid(), Guid.NewGuid(), expiresAt: Now.AddSeconds(-1));

        Assert.False(cache.TryGet("api", "secret-key", out string? _));
    }

    [Fact]
    public async Task InvalidateKeyTenantAndApp_RemoveMatchingEntriesImmediately()
    {
        var clock = new ControlTestClock(Now);
        using KyberwareCredentialCache cache = CreateCache(clock);

        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        Guid keyA1 = Guid.NewGuid();
        Guid keyA2 = Guid.NewGuid();
        Guid appB1 = Guid.NewGuid();
        Guid keyB1 = Guid.NewGuid();

        cache.Set("api", "k-a1", "a1", keyA1, tenantA, expiresAt: Now.AddHours(1));
        cache.Set("api", "k-a2", "a2", keyA2, tenantA, expiresAt: Now.AddHours(1));
        cache.Set("sdk", "k-b1", "b1", keyB1, tenantB, expiresAt: Now.AddHours(1), appId: appB1);

        await cache.InvalidateKeyAsync(keyA1);
        Assert.False(cache.TryGet("api", "k-a1", out string? _));
        Assert.True(cache.TryGet("api", "k-a2", out string? _));
        Assert.True(cache.TryGet("sdk", "k-b1", out string? _));

        await cache.InvalidateTenantAsync(tenantA);
        Assert.False(cache.TryGet("api", "k-a2", out string? _));
        Assert.True(cache.TryGet("sdk", "k-b1", out string? _));

        await cache.InvalidateAppAsync(appB1);
        Assert.False(cache.TryGet("sdk", "k-b1", out string? _));
    }

    [Fact]
    public void Set_WithStaleSnapshotGenerationAfterInvalidation_DoesNotRepopulate()
    {
        var clock = new ControlTestClock(Now);
        using KyberwareCredentialCache cache = CreateCache(clock);

        Guid keyId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        long captured = cache.CaptureGeneration();

        cache.InvalidateKey(keyId);
        cache.Set("api", "revoked-secret", "identity", keyId, tenantId, snapshotGeneration: captured);

        Assert.False(cache.TryGet("api", "revoked-secret", out string? _));
    }

    /// <summary>After an interruption, nobody knows which keys were revoked. A verification that is running is one of them.</summary>
    [Fact]
    public void InvalidateAll_DropsEachCredential_AndTheResultOfARunningVerification()
    {
        using KyberwareCredentialCache cache = CreateCache(new ControlTestClock(Now));
        cache.Set("api", "cached", "identity", Guid.NewGuid(), Guid.NewGuid());
        long captured = cache.CaptureGeneration();

        cache.InvalidateAll();

        Assert.False(cache.TryGet<string>("api", "cached", out _));
        cache.Set("api", "running", "identity", Guid.NewGuid(), Guid.NewGuid(), snapshotGeneration: captured);
        Assert.False(cache.TryGet<string>("api", "running", out _));
        cache.Set("api", "later", "identity", Guid.NewGuid(), Guid.NewGuid(), snapshotGeneration: cache.CaptureGeneration());
        Assert.True(cache.TryGet<string>("api", "later", out _));
    }

    /// <summary>
    /// The requests of many phones arrive at the same moment, and their network has only a few attempts. Without the cache, a
    /// request also uses the check that runs, but not one that ended before.
    /// </summary>
    [Theory]
    [InlineData(60, 1)]
    [InlineData(0, 2)]
    public async Task TheRequestsThatArriveDuringACheck_ShareIt(int cacheSeconds, int checksWithOneMoreRequest)
    {
        using KyberwareCredentialCache cache = CreateCache(new StepClock(), cacheSeconds: cacheSeconds);
        ObservedCheck check = new(cache);

        Task<SdkKeyCandidate?>[] requests = [.. Enumerable.Range(0, 40).Select(_ => check.RequestAsync())];
        Assert.Equal((1, 1), (check.Count, cache.RunningChecks));
        check.EndWith(check.Key);

        Assert.All(await Task.WhenAll(requests), found => Assert.Same(check.Key, found));
        Assert.Equal((1, 0), (check.Count, cache.RunningChecks));

        // This request looked into the cache before the check ended, and comes here only now.
        Task<SdkKeyCandidate?> late = check.RequestAsync();
        check.EndWith(check.Key);
        Assert.Same(check.Key, await late);
        Assert.Equal((checksWithOneMoreRequest, 0), (check.Count, cache.RunningChecks));
    }

    /// <summary>The reason can be the first request, for example no attempt left for its network, or no answer of the database.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACheckWithoutASuccess_IsOnlyForTheRequestThatStartedIt(bool isError)
    {
        using KyberwareCredentialCache cache = CreateCache(new StepClock());
        ObservedCheck check = new(cache);

        Task<SdkKeyCandidate?> first = check.RequestAsync();
        Task<SdkKeyCandidate?>[] others = [.. Enumerable.Range(0, 5).Select(_ => check.RequestAsync())];
        Assert.Equal(1, check.Count);

        if (isError)
        {
            check.EndWith(new InvalidOperationException("The database did not answer."));
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        }
        else
        {
            check.EndWith(result: null);
            Assert.Null(await first);
        }

        await check.StartedAsync(6);
        check.EndWith(check.Key);

        Assert.All(await Task.WhenAll(others), found => Assert.Same(check.Key, found));
        Assert.Equal((6, 0), (check.Count, cache.RunningChecks));
    }

    [Fact]
    public async Task TheClientThatHangsUp_EndsNeitherTheCheckNorTheOtherRequests()
    {
        using KyberwareCredentialCache cache = CreateCache(new StepClock());
        ObservedCheck check = new(cache);
        using CancellationTokenSource first = new();
        using CancellationTokenSource second = new();

        Task<SdkKeyCandidate?> started = check.RequestFromAsync(first.Token);
        Task<SdkKeyCandidate?> waited = check.RequestFromAsync(second.Token);
        Task<SdkKeyCandidate?> stayed = check.RequestAsync();
        await first.CancelAsync();
        await second.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waited.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(check.Token.CanBeCanceled);
        check.EndWith(check.Key);

        Assert.Same(check.Key, await stayed);
        Assert.Same(check.Key, await started);
        Assert.Equal((1, 0), (check.Count, cache.RunningChecks));
    }

    /// <summary>
    /// A dead connection to the database can hold the first check for more than one minute. The other requests wait two seconds
    /// for it, and then one check of their own is enough again.
    /// </summary>
    [Fact]
    public async Task ACheckThatHangs_DoesNotHoldTheOtherRequests()
    {
        StepClock clock = new();
        using KyberwareCredentialCache cache = CreateCache(clock);
        ObservedCheck check = new(cache);

        Task<SdkKeyCandidate?> first = check.RequestAsync();
        check.Hang();
        Task<SdkKeyCandidate?> second = check.RequestAsync();
        Task<SdkKeyCandidate?> third = check.RequestAsync();
        Assert.Equal(1, check.Count);

        Assert.Equal(2, Assert.Single(await clock.EndWaitsAsync(1)));
        await check.StartedAsync(2);
        check.EndWith(check.Key);
        Assert.Same(check.Key, await second);

        Assert.Equal(2, Assert.Single(await clock.EndWaitsAsync(1)));
        Assert.Same(check.Key, await third.WaitAsync(StepClock.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(2, check.Count);
        Assert.False(first.IsCompleted);
    }

    /// <summary>
    /// The phones of one network arrive at the same moment, so their two seconds also end at the same moment. If each of them started
    /// a check then, they would use up the attempts of the network, and a correct key would be refused.
    /// </summary>
    [Fact]
    public async Task ACheckThatHangs_GetsOneReplacement_AlsoWhenManyRequestsWait()
    {
        StepClock clock = new();
        using KyberwareCredentialCache cache = CreateCache(clock);
        ObservedCheck check = new(cache);

        Task<SdkKeyCandidate?> first = check.RequestAsync();
        check.Hang();
        Task<SdkKeyCandidate?>[] others = [.. Enumerable.Range(0, 39).Select(_ => check.RequestAsync())];
        Assert.All(await clock.EndWaitsAsync(39), static seconds => Assert.Equal(2, seconds));
        await check.StartedAsync(2);
        await clock.WaitedForAsync();
        check.EndWith(check.Key);

        Assert.All(await Task.WhenAll(others).WaitAsync(StepClock.Patience, TestContext.Current.CancellationToken), found => Assert.Same(check.Key, found));
        Assert.Equal((2, 0), (check.Count, cache.RunningChecks));
        Assert.False(first.IsCompleted);
    }

    /// <summary>The database does not answer anymore. No request waits for the others without an end.</summary>
    [Fact]
    public async Task WhenTheReplacementHangsToo_EachRequestChecksTheKeyItself()
    {
        StepClock clock = new();
        using KyberwareCredentialCache cache = CreateCache(clock);
        ObservedCheck check = new(cache);

        _ = check.RequestAsync();
        Task<SdkKeyCandidate?>[] others = [.. Enumerable.Range(0, 4).Select(_ => check.RequestAsync())];
        check.Hang();
        _ = await clock.EndWaitsAsync(4);
        await check.StartedAsync(2);
        check.Hang();
        Assert.All(await clock.EndWaitsAsync(3), static seconds => Assert.Equal(2, seconds));
        await check.StartedAsync(5);
        check.EndWith(check.Key);

        for (int ended = 0; ended < 3; ended++)
        {
            Task<SdkKeyCandidate?> next = await Task.WhenAny(others).WaitAsync(StepClock.Patience, TestContext.Current.CancellationToken);
            Assert.Same(check.Key, await next);
            others = [.. others.Except([next])];
        }

        Assert.False(Assert.Single(others).IsCompleted);
    }

    /// <summary>
    /// A check can wait longer for a place than the other requests wait for a check that hangs. If each of them then started a check
    /// of its own, they would take many places for one key.
    /// </summary>
    [Fact]
    public async Task ACheckThatWaitsForAPlace_DoesNotHang()
    {
        StepClock clock = new();
        using KyberwareCredentialCache cache = CreateCache(clock);
        ObservedCheck check = new(cache);

        Task<SdkKeyCandidate?> first = check.RequestAsync();
        check.Last!.IsAtGate = true;
        Task<SdkKeyCandidate?>[] others = [.. Enumerable.Range(0, 5).Select(_ => check.RequestAsync())];
        Assert.All(await clock.EndWaitsAsync(5), static seconds => Assert.Equal(2, seconds));
        _ = await clock.EndWaitsAsync(5);
        await clock.WaitedForAsync();
        Assert.Equal(1, check.Count);
        check.EndWith(check.Key);

        Assert.All(await Task.WhenAll([first, .. others]), found => Assert.Same(check.Key, found));
        Assert.Equal((1, 0), (check.Count, cache.RunningChecks));
    }

    /// <summary>The check goes on for a client that still waits. When all of them hung up, it must not keep its place in the queue.</summary>
    [Fact]
    public async Task ACheckIsAbandoned_OnlyWhenEachClientHungUp()
    {
        using KyberwareCredentialCache cache = CreateCache(new StepClock());
        ObservedCheck check = new(cache);
        using CancellationTokenSource first = new();
        using CancellationTokenSource second = new();

        Task<SdkKeyCandidate?> started = check.RequestFromAsync(first.Token);
        Task<SdkKeyCandidate?> waited = check.RequestFromAsync(second.Token);
        CancellationToken abandoned = check.Last!.Abandoned;

        await first.CancelAsync();
        Assert.False(abandoned.IsCancellationRequested);
        await second.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waited.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(abandoned.IsCancellationRequested);

        check.EndWith(check.Key);
        Assert.Same(check.Key, await started);
    }

    /// <summary>
    /// Each client of a check hung up, so it left the queue without a calculation. That says nothing about the key of a client that comes
    /// at this moment.
    /// </summary>
    [Fact]
    public async Task ACheckThatEachClientLeft_IsNotTheAnswerForTheNextOne()
    {
        using KyberwareCredentialCache cache = CreateCache(new StepClock());
        ObservedCheck key = new(cache);
        TaskCompletionSource<KeyCheckResult<SdkKeyCandidate>> end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource client = new();

        Task<KeyCheckResult<SdkKeyCandidate>> left = cache.CheckOnceAsync("sdk", ObservedCheck.Presented, (_, _) => end.Task, client.Token);
        await client.CancelAsync();
        Task<SdkKeyCandidate?> next = key.RequestAsync();
        end.SetResult(new KeyCheckResult<SdkKeyCandidate>(Candidate: null, IsBusy: true));
        Assert.True((await left.WaitAsync(StepClock.Patience, TestContext.Current.CancellationToken)).IsBusy);

        await key.StartedAsync(1);
        key.EndWith(key.Key);
        Assert.Same(key.Key, await next.WaitAsync(StepClock.Patience, TestContext.Current.CancellationToken));
    }

    /// <summary>A second check of the same key can have a success while this one waits for a place. A key in memory needs no place.</summary>
    [Fact]
    public async Task ACheckWithoutAPlace_LooksIntoTheMemoryAgain()
    {
        using KyberwareCredentialCache cache = CreateCache(new StepClock());
        ObservedCheck key = new(cache);

        KeyCheckResult<SdkKeyCandidate> result = await cache.CheckOnceAsync(
            "sdk",
            ObservedCheck.Presented,
            (_, _) =>
            {
                cache.Set("sdk", ObservedCheck.Presented, key.Key);
                return Task.FromResult(new KeyCheckResult<SdkKeyCandidate>(Candidate: null, IsBusy: true));
            },
            TestContext.Current.CancellationToken);

        Assert.Same(key.Key, result.Candidate);
        Assert.False(result.IsBusy);
    }

    /// <summary>The check read the key before the revocation. A request that comes after the revocation must not use it.</summary>
    [Theory]
    [InlineData("key")]
    [InlineData("tenant")]
    [InlineData("app")]
    [InlineData("all")]
    public async Task ARevocationDuringACheck_IsAlsoForTheRequestsThatWait(string revoked)
    {
        using KyberwareCredentialCache cache = CreateCache(new StepClock());
        ObservedCheck check = new(cache);
        _ = check.RequestAsync();

        switch (revoked)
        {
            case "key":
                await cache.InvalidateKeyAsync(check.Key.KeyId);
                break;
            case "tenant":
                await cache.InvalidateTenantAsync(check.Key.TenantId);
                break;
            case "app":
                await cache.InvalidateAppAsync(check.Key.AppId);
                break;
            default:
                cache.InvalidateAll();
                break;
        }

        Task<SdkKeyCandidate?> later = check.RequestAsync();
        Assert.Equal(1, check.Count);
        check.EndWith(check.Key);
        await check.StartedAsync(2);
        check.EndWith(result: null);

        Assert.Null(await later);
        Assert.False(cache.TryGet<SdkKeyCandidate>("sdk", ObservedCheck.Presented, out _));
        Assert.Equal(0, cache.RunningChecks);
    }

    /// <summary>The client keeps a message while its connection is away, so nobody looks at the connection first.</summary>
    [Fact]
    public async Task ARevocation_IsPublished_AlsoWhileTheConnectionIsAway()
    {
        (IConnectionMultiplexer valkey, ISubscriber subscriber) = Valkey();
        _ = valkey.IsConnected.Returns(false);
        using KyberwareCredentialCache cache = CreateCache(new ControlTestClock(Now), valkey);
        Guid keyId = Guid.NewGuid();

        await cache.InvalidateKeyAsync(keyId);

        _ = await subscriber.Received(1).PublishAsync(
            RedisChannel.Literal(KyberwareCredentialCache.InvalidationChannel), "key:" + keyId.ToString("D"), Arg.Any<CommandFlags>());
    }

    /// <summary>The revocation is stored by then, so the caller gets no error. The operator gets a warning with the reason.</summary>
    [Fact]
    public async Task ARevocationThatNobodyCanBeToldAbout_IsAWarning_AndThisReplicaRefusesTheKeyAtOnce()
    {
        (IConnectionMultiplexer valkey, ISubscriber subscriber) = Valkey();
        _ = subscriber.PublishAsync(default, default, default).ReturnsForAnyArgs(
            Task.FromException<long>(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "No connection.")));
        CollectingLogger log = new();
        using KyberwareCredentialCache cache = CreateCache(new ControlTestClock(Now), valkey, log);
        Guid keyId = Guid.NewGuid();
        cache.Set("api", "revoked", "identity", keyId, Guid.NewGuid());

        await cache.InvalidateKeyAsync(keyId);

        Assert.False(cache.TryGet<string>("api", "revoked", out _));
        (int id, string text) = Assert.Single(log.Entries);
        Assert.Equal(5904, id);
        Assert.Contains($"key {keyId}", text, StringComparison.Ordinal);
        Assert.Contains("60 s", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SubscriberApplyMessage_InvalidatesTargetAndIgnoresMalformedPayloads()
    {
        var clock = new ControlTestClock(Now);
        using KyberwareCredentialCache cache = CreateCache(clock);
        using var subscriber = new CredentialCacheInvalidationSubscriber(
            cache,
            TimeProvider.System,
            NullLogger<CredentialCacheInvalidationSubscriber>.Instance);

        Guid keyId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid appId = Guid.NewGuid();

        cache.Set("api", "k1", "v1", keyId, tenantId);
        cache.Set("sdk", "k2", "v2", Guid.NewGuid(), tenantId, appId: appId);

        subscriber.ApplyMessage("invalid");
        subscriber.ApplyMessage("key:not-a-guid");
        Assert.True(cache.TryGet("api", "k1", out string? _));

        subscriber.ApplyMessage("key:" + keyId.ToString("D"));
        Assert.False(cache.TryGet("api", "k1", out string? _));
        Assert.True(cache.TryGet("sdk", "k2", out string? _));

        subscriber.ApplyMessage("app:" + appId.ToString("D"));
        Assert.False(cache.TryGet("sdk", "k2", out string? _));
    }

    /// <summary>Without Valkey, a replica hears about a revocation late. That must not turn its shutdown into an error.</summary>
    [Fact]
    public async Task SubscriberStop_WhileSubscribingToAnUnreachableValkey_DoesNotFault()
    {
        ConfigurationOptions options = new()
        {
            AbortOnConnectFail = false,
            ConnectTimeout = 100,
            ConnectRetry = 0,

            // The subscription waits this long for a connection before it fails.
            SyncTimeout = 1000,
            AsyncTimeout = 1000,
        };
        options.EndPoints.Add("127.0.0.1", 1);

        using KyberwareCredentialCache cache = CreateCache(new ControlTestClock(Now));
        await using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(options);
        using CredentialCacheInvalidationSubscriber subscriber = new(
            cache,
            TimeProvider.System,
            NullLogger<CredentialCacheInvalidationSubscriber>.Instance,
            redis);

        // The stop comes while the subscription still waits, so it fails only after the stopping token is cancelled.
        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Null(await Record.ExceptionAsync(() => subscriber.ExecuteTask!));
    }

    private static KyberwareCredentialCache CreateCache(
        TimeProvider clock,
        IConnectionMultiplexer? valkey = null,
        ILogger<KyberwareCredentialCache>? logger = null,
        int cacheSeconds = 60) => new(
        Options.Create(new KyberwareIdentityOptions { CredentialCacheSeconds = cacheSeconds }),
        clock,
        valkey,
        logger);

    private static (IConnectionMultiplexer Valkey, ISubscriber Subscriber) Valkey()
    {
        IConnectionMultiplexer valkey = Substitute.For<IConnectionMultiplexer>();
        ISubscriber subscriber = Substitute.For<ISubscriber>();
        _ = valkey.GetSubscriber(Arg.Any<object?>()).Returns(subscriber);

        return (valkey, subscriber);
    }

    /// <summary>A check of one key that waits until the test ends it.</summary>
    private sealed class ObservedCheck(KyberwareCredentialCache cache)
    {
        internal const string Presented = "kybsdk_prefix_secret";

        private TaskCompletionSource<SdkKeyCandidate?> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        internal SdkKeyCandidate Key { get; } = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [], "active", Now);

        /// <summary>How many checks started.</summary>
        internal int Count => Volatile.Read(ref _count);

        /// <summary>The token of the last check.</summary>
        internal CancellationToken Token { get; private set; }

        internal Task<SdkKeyCandidate?> RequestAsync() => RequestFromAsync(TestContext.Current.CancellationToken);

        /// <summary>The last check, for the queue of the gate.</summary>
        internal KeyCheck? Last { get; private set; }

        /// <summary>A request of a client that can hang up.</summary>
        internal async Task<SdkKeyCandidate?> RequestFromAsync(CancellationToken client) => (await cache.CheckOnceAsync<SdkKeyCandidate>(
            "sdk",
            Presented,
            async (check, token) =>
            {
                Last = check;
                Token = token;
                _ = Interlocked.Increment(ref _count);

                return new KeyCheckResult<SdkKeyCandidate>(await _end.Task);
            },
            client)).Candidate;

        /// <summary>Waits until this number of checks started.</summary>
        internal async Task StartedAsync(int count)
        {
            for (int i = 0; i < 1000 && Count < count; i++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken);
            }

            Assert.Equal(count, Count);
        }

        /// <summary>The checks that run now never end.</summary>
        internal void Hang() => _ = Next();

        /// <summary>Ends the checks that run. The next ones wait again.</summary>
        internal void EndWith(SdkKeyCandidate? result) => Next().SetResult(result);

        internal void EndWith(Exception error) => Next().SetException(error);

        private TaskCompletionSource<SdkKeyCandidate?> Next() =>
            Interlocked.Exchange(ref _end, new(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    private sealed class CollectingLogger : ILogger<KyberwareCredentialCache>
    {
        internal List<(int Id, string Text)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((eventId.Id, formatter(state, exception)));
    }
}
