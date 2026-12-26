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
        ILogger<KyberwareCredentialCache>? logger = null) => new(
        Options.Create(new KyberwareIdentityOptions { CredentialCacheSeconds = 60 }),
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
