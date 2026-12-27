using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Edge.Resolution;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Data;

using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Npgsql;

using NSubstitute;

using StackExchange.Redis;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// What an edge node does with the messages that tell it to drop cached entries. All tenants share one queue, so
/// no tenant may push out the messages of another, and no message may be lost without an effect.
/// </summary>
public sealed class CacheInvalidationSubscriberTests
{
    private const int Capacity = CacheInvalidationSubscriber.QueueCapacity;

    private static readonly CacheInvalidationMessage OtherTenant = new("tenant", TenantId: Guid.Parse("0197e2f0-0000-7000-8000-000000000001"));

    private static readonly string OtherTenantTag = LinkCacheKeys.TenantTag(OtherTenant.TenantId!.Value);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The cache invalidation subscriber must not fault when the host stops while a subscription to an
    /// unreachable Valkey is still in flight. Valkey being down only costs latency; it must not
    /// turn an ordinary shutdown into an error.
    /// </summary>
    [Fact]
    public async Task Stop_WhileSubscribingToAnUnreachableValkey_DoesNotFault()
    {
        ConfigurationOptions options = new()
        {
            AbortOnConnectFail = false,
            ConnectTimeout = 100,
            // The backlog waits SyncTimeout for a connection before failing the subscription.
            SyncTimeout = 1000,
            AsyncTimeout = 1000,
            ConnectRetry = 0,
        };
        options.EndPoints.Add("127.0.0.1", 1);

        await using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(options);
        await using ServiceProvider services = new ServiceCollection().AddHybridCache().Services.BuildServiceProvider();
        await using NpgsqlDataSource postgres = NpgsqlDataSource.Create("Host=postgres.invalid");
        await using KyberwareReadDataSource database = new(postgres, isReplica: true);
        using CacheInvalidationSubscriber subscriber = new(
            services.GetRequiredService<HybridCache>(),
            database,
            TimeProvider.System,
            NullLogger<CacheInvalidationSubscriber>.Instance,
            redis);

        // ExecuteAsync runs in the background, so give it time to reach the subscription, then stop
        // while the subscription is still waiting (SyncTimeout) for a connection that never comes.
        // It fails only after the stopping token has been cancelled.
        await subscriber.StartAsync(Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        await subscriber.StopAsync(Ct);

        Exception? fault = await Record.ExceptionAsync(() => subscriber.ExecuteTask!);
        Assert.Null(fault);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANodeThatStartedWithoutValkey_HasOneHandler_HoweverManyAttemptsFailed(bool clientSubscribes)
    {
        await using Node node = await Node.StartAsync(failedAttempts: 3);

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await node.Clock.WaitedForAsync();
            node.ClientSubscribes(clientSubscribes && attempt == 3);
            node.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        // Until now, nobody told the node about changes, and it has cached entries all the same.
        await node.DroppedAsync("*");
        await node.ApplyAsync([]);
        _ = Assert.Single(node.Handlers);
        Assert.Equal(clientSubscribes ? 3 : 4, node.Attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AfterAnInterruption_EveryEntryIsDropped_ButNotBeforeTheNodeIsSubscribedAgain(bool clientSubscribes)
    {
        await using Node node = await Node.StartAsync();
        await node.ApplyAsync([Link("shop", 1)]);
        Assert.Equal(0, node.DropsOf("*"));

        // The connection of the messages is back first, and the client needs both to subscribe.
        node.Interrupt();
        node.Restore(ConnectionType.Subscription, both: false);
        await node.Clock.WaitedForAsync();
        Assert.Equal(1, node.Attempts);
        Assert.Equal(0, node.DropsOf("*"));

        // A drop that comes too early misses the changes from then until the node is subscribed.
        bool? subscribed = null;
        node.Cache.Dropping = what => subscribed = what == "*" ? node.IsSubscribed : subscribed;
        node.ClientSubscribes(clientSubscribes);
        node.Restore(ConnectionType.Interactive);
        node.Clock.Advance(TimeSpan.FromMilliseconds(100));
        await node.DroppedAsync("*");

        Assert.True(subscribed);
        Assert.StartsWith("No subscription", Assert.Single(node.Warnings), StringComparison.Ordinal);

        await node.ApplyAsync([Link("shop", 2)]);
        _ = Assert.Single(node.Handlers);
        Assert.Equal(1, node.DropsOf("*"));
    }

    [Fact]
    public async Task AConnectionThatIsBack_EndsTheWaitForTheNextAttempt()
    {
        await using Node node = await Node.StartAsync(failedAttempts: 1);
        await node.Clock.WaitedForAsync();

        // The clock stands still.
        node.Restore(ConnectionType.Subscription);

        await node.DroppedAsync("*");
        Assert.Equal(2, node.Attempts);
    }

    [Theory]
    [InlineData(RedisProtocol.Resp2, 0)]
    [InlineData(RedisProtocol.Resp3, 1)]
    public async Task AnInterruptionOfTheConnectionForCommands_CountsOnlyWhenTheMessagesUseItToo(RedisProtocol protocol, int drops)
    {
        await using Node node = await Node.StartAsync(protocol: protocol);
        int looks = node.Looks;

        node.Restore(ConnectionType.Interactive);
        await UntilAsync(() => node.Looks > looks, "the node to look at its subscription");
        await UntilAsync(() => node.DropsOf("*") == drops, "the drop of every entry");

        await node.ApplyAsync([Link("shop", 1)]);
        Assert.Equal(drops, node.DropsOf("*"));
    }

    [Fact]
    public async Task AConnectionThatFlaps_DropsEveryEntryOnlyOnceInAnInterval()
    {
        await using Node node = await Node.StartAsync();
        await node.FlapAsync();
        await node.DroppedAsync("*");

        for (int flap = 2; flap <= 5; flap++)
        {
            await node.FlapAsync();
        }

        // These interruptions came after that drop, so one more is necessary, but not yet.
        await node.Clock.WaitedForAsync();
        Assert.Equal(1, node.DropsOf("*"));

        node.Clock.Advance(CacheInvalidationSubscriber.DropAllInterval);
        await UntilAsync(() => node.DropsOf("*") == 2, "the second drop of every entry");
        await node.ApplyAsync([Link("shop", 1)]);
        Assert.Equal(2, node.DropsOf("*"));
    }

    [Fact]
    public async Task ChangesThatOneTenantRepeats_DoNotPushOutTheChangeOfAnother()
    {
        await using Node node = await Node.StartAsync();
        await node.HoldAtAsync(Link("busy", 0));

        await node.PublishAsync([OtherTenant]);

        for (int round = 0; round < 3; round++)
        {
            await node.PublishAsync(Links("busy", Capacity / 2));
        }

        node.Cache.Release();
        await node.DroppedAsync(OtherTenantTag);
        await node.DroppedAsync(Key(Link("busy", Capacity / 2)));

        // An equal message that waits covers the later ones, so nothing is dropped twice.
        Assert.Equal(1 + 1 + (Capacity / 2), node.Cache.Dropped.Count);
        Assert.Empty(node.Warnings);
    }

    [Fact]
    public async Task AMessageThatArrivesWhileAnEqualOneIsApplied_IsAppliedToo()
    {
        await using Node node = await Node.StartAsync();
        await node.HoldAtAsync(Link("shop", 1));

        // The visitor of this moment can still get the old value, so the second change needs its own drop.
        await node.PublishAsync([Link("shop", 1)]);
        node.Cache.Release();

        await UntilAsync(() => node.Cache.Dropped.Count == 2, "the second message to be applied");
        Assert.All(node.Cache.Dropped, dropped => Assert.Equal(Key(Link("shop", 1)), dropped));
    }

    [Fact]
    public async Task MoreMessagesThanTheQueueHolds_DropEveryEntry_AndLogOneWarning()
    {
        await using Node node = await Node.StartAsync();
        await OverflowAsync(node);

        await node.DroppedAsync("*");

        // The queue works again. The messages that waited are covered, so none of them is applied.
        await node.PublishAsync([Link("shop", 1)]);
        await node.DroppedAsync(Key(Link("shop", 1)));
        Assert.Equal([Key(Link("busy", 0)), "*", Key(Link("shop", 1))], node.Cache.Dropped);
        _ = Assert.Single(node.Warnings);
    }

    [Fact]
    public async Task AFloodThatDoesNotEnd_DoesNotDropEveryEntryAllTheTime()
    {
        await using Node node = await Node.StartAsync();
        await OverflowAsync(node);
        await node.DroppedAsync("*");

        // The flood goes on, and time stands still.
        await OverflowAsync(node);
        await node.Clock.WaitedForAsync();
        await node.PublishAsync(Links("busy", 2 * Capacity));
        await node.PublishAsync([OtherTenant]);
        Assert.Equal(1, node.DropsOf("*"));

        // One drop covers everything that arrived before it.
        node.Clock.Advance(CacheInvalidationSubscriber.DropAllInterval);
        await UntilAsync(() => node.DropsOf("*") == 2, "the second drop of every entry");
        await node.PublishAsync([Link("shop", 1)]);
        await node.DroppedAsync(Key(Link("shop", 1)));
        Assert.DoesNotContain(OtherTenantTag, node.Cache.Dropped);
        Assert.Equal(2, node.Warnings.Count);
    }

    [Fact]
    public async Task WhateverArrivesAtTheSameTime_ADropFollowsEachMessage()
    {
        await using Node node = await Node.StartAsync();
        ConcurrentQueue<(string What, bool Sent)> events = new();
        node.Cache.Dropping = what => events.Enqueue((what, false));

        // The node stands still until the queue overflows, and then it works while the messages go on.
        node.Cache.Hold();
        Task senders = Task.WhenAll(Enumerable.Range(1, 4).Select(sender => Task.Run(
            async () =>
            {
                for (int i = 0; i < 8 * Capacity; i++)
                {
                    CacheInvalidationMessage link = Link("busy", i * sender * 7919 % (2 * Capacity));
                    events.Enqueue((Key(link), true));
                    await node.PublishAsync([link]);

                    if (i == 2 * Capacity)
                    {
                        node.Cache.Release();
                    }
                }
            },
            Ct)));

        while (!senders.IsCompleted)
        {
            node.Clock.Advance(CacheInvalidationSubscriber.DropAllInterval);
            await Task.Yield();
        }

        await senders;
        await node.PublishAsync([OtherTenant]);
        await UntilAsync(
            () =>
            {
                node.Clock.Advance(CacheInvalidationSubscriber.DropAllInterval);
                return events.Last() is (var what, false) && (what == OtherTenantTag || what == "*");
            },
            "the last message to be applied");

        HashSet<string> open = [];

        foreach ((string what, bool sent) in events)
        {
            if (sent)
            {
                _ = open.Add(what);
            }
            else if (what == "*")
            {
                open.Clear();
            }
            else
            {
                _ = open.Remove(what);
            }
        }

        Assert.Empty(open);
        Assert.Contains(("*", false), events);
    }

    [Fact]
    public async Task WithAReadReplica_EachMessageIsAppliedAgain_WhenTheReplicaHadTimeForTheChange()
    {
        await using Node node = await Node.StartAsync(replica: true);

        await node.ApplyAsync([OtherTenant]);
        Assert.Equal(1, node.DropsOf(OtherTenantTag));

        // The first look can come at once after the message, so it is too early.
        await node.NextLookAsync();
        Assert.Equal(1, node.DropsOf(OtherTenantTag));

        await node.NextLookAsync();
        Assert.Equal(2, node.DropsOf(OtherTenantTag));

        await node.NextLookAsync();
        await node.NextLookAsync();
        Assert.Equal(2, node.DropsOf(OtherTenantTag));
    }

    [Fact]
    public async Task WithoutAReadReplica_NoMessageIsAppliedAgain()
    {
        await using Node node = await Node.StartAsync();

        await node.PublishAsync([Link("shop", 1), Link("shop", 2)]);
        await node.DroppedAsync(Key(Link("shop", 2)));

        Assert.False(node.Clock.IsWaitedFor);
    }

    [Fact]
    public async Task AMessageThatComesAgain_IsRepeatedOnce_AfterTheLastOne()
    {
        await using Node node = await Node.StartAsync(replica: true);

        // A tenant that repeats a change does not double the work of the node.
        for (int interval = 1; interval <= 3; interval++)
        {
            await node.ApplyAsync([OtherTenant]);
            await node.NextLookAsync();
            Assert.Equal(interval, node.DropsOf(OtherTenantTag));
        }

        await node.NextLookAsync();
        await node.NextLookAsync();
        Assert.Equal(4, node.DropsOf(OtherTenantTag));
    }

    [Fact]
    public async Task TheRepetition_DoesNotHoldTheQueue()
    {
        await using Node node = await Node.StartAsync(replica: true);
        await node.ApplyAsync([OtherTenant]);
        await node.NextLookAsync();

        node.Cache.Hold();
        node.Clock.Advance(CacheInvalidationSubscriber.RepeatInterval);
        await UntilAsync(() => node.DropsOf(OtherTenantTag) == 2, "the repetition to start");

        // It does not end, and the next change is applied all the same.
        await node.PublishAsync([Link("shop", 1)]);
        await node.DroppedAsync(Key(Link("shop", 1)));
    }

    [Fact]
    public async Task MoreMessagesThanTheNodeRemembers_AreRepeatedAsADropOfEveryEntry()
    {
        await using Node node = await Node.StartAsync(replica: true);

        // In parts, so that the queue does not overflow.
        for (int part = 1; part <= 3; part++)
        {
            await node.ApplyAsync(Links("busy" + part, Capacity / 2));
        }

        int applied = node.Cache.Dropped.Count;
        Assert.Equal(0, node.DropsOf("*"));

        await node.NextLookAsync();
        await node.NextLookAsync();
        Assert.Equal(1, node.DropsOf("*"));
        Assert.InRange(node.Cache.Dropped.Count - applied, 1, Capacity + 1);
    }

    [Fact]
    public async Task Stop_WhileAMessageWaitsForItsRepetition_EndsAtOnce()
    {
        Node node = await Node.StartAsync(replica: true);
        await node.ApplyAsync([OtherTenant]);
        await node.Clock.WaitedForAsync();

        await node.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(1, node.DropsOf(OtherTenantTag));
        Assert.Empty(node.Warnings);
    }

    private static async Task OverflowAsync(Node node)
    {
        await node.HoldAtAsync(Link("busy", 0));
        await node.PublishAsync(Links("busy", Capacity));
        await node.PublishAsync([OtherTenant]);
        node.Cache.Release();
    }

    private static CacheInvalidationMessage Link(string host, int number) =>
        new("link", Host: host, Slug: number.ToString(CultureInfo.InvariantCulture));

    private static IEnumerable<CacheInvalidationMessage> Links(string host, int count) =>
        Enumerable.Range(1, count).Select(number => Link(host, number));

    private static string Key(CacheInvalidationMessage link) => LinkCacheKeys.Link(link.Host!, link.Slug!);

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        long started = Stopwatch.GetTimestamp();

        while (!condition())
        {
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10), "Timed out waiting for " + what);
            await Task.Delay(TimeSpan.FromMilliseconds(5), Ct);
        }
    }

    /// <summary>An edge node, as far as the subscriber sees it: a cache, a log, and a Valkey whose messages the test sends.</summary>
    private sealed class Node : IAsyncDisposable
    {
        private readonly TaskCompletionSource _subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Nothing connects to it: the subscriber only asks whether it is a replica.
        private readonly NpgsqlDataSource _postgres = NpgsqlDataSource.Create("Host=postgres.invalid");
        private readonly KyberwareReadDataSource _database;
        private readonly CacheInvalidationSubscriber _subscriber;

        private readonly IConnectionMultiplexer _valkey = Substitute.For<IConnectionMultiplexer>();
        private volatile EndPoint? _subscribedAt;
        private volatile bool _connected = true;
        private int _looks;
        private int _applied;

        private Node(bool replica, int failedAttempts, RedisProtocol protocol)
        {
            ISubscriber channel = Substitute.For<ISubscriber>();
            _ = channel.IsConnected(default).ReturnsForAnyArgs(_ => _connected);
            _ = channel.SubscribedEndpoint(default).ReturnsForAnyArgs(_ =>
            {
                Interlocked.Increment(ref _looks);
                return _subscribedAt;
            });
            _ = channel.UnsubscribeAsync(default).ReturnsForAnyArgs(_ =>
            {
                Handlers.Clear();
                return Task.CompletedTask;
            });
            _ = channel.SubscribeAsync(default, Arg.Any<Action<RedisChannel, RedisValue>>()).ReturnsForAnyArgs(call =>
            {
                // The real client also keeps the handler of an attempt that fails.
                Handlers.Add(call.Arg<Action<RedisChannel, RedisValue>>());

                if (++Attempts <= failedAttempts)
                {
                    return Task.FromException(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "No connection."));
                }

                _subscribedAt = Address;
                _ = _subscribed.TrySetResult();
                return Task.CompletedTask;
            });
            _ = _valkey.GetSubscriber().Returns(channel);
            _ = _valkey.GetServer(Address).Protocol.Returns(protocol);

            _database = new KyberwareReadDataSource(_postgres, replica);
            _subscriber = new CacheInvalidationSubscriber(Cache, _database, Clock, new WarningLogger(Warnings), _valkey);
        }

        internal RecordingCache Cache { get; } = new();

        internal ManualClock Clock { get; } = new();

        internal ConcurrentQueue<string> Warnings { get; } = new();

        internal List<Action<RedisChannel, RedisValue>> Handlers { get; } = [];

        internal int Attempts { get; private set; }

        /// <summary>How often the node looked whether it is subscribed.</summary>
        internal int Looks => Volatile.Read(ref _looks);

        internal bool IsSubscribed => _subscribedAt is not null;

        private static IPEndPoint Address { get; } = new(IPAddress.Loopback, 6379);

        /// <summary>The connection is back, and the client subscribes with the handler that it kept.</summary>
        internal void ClientSubscribes(bool subscribes)
        {
            if (subscribes)
            {
                _subscribedAt = Address;
                _ = _subscribed.TrySetResult();
            }
        }

        /// <summary>Both connections of the client end, and the subscription with them.</summary>
        internal void Interrupt()
        {
            _connected = false;
            _subscribedAt = null;
        }

        /// <summary>One connection is back. The client can subscribe only with both.</summary>
        internal void Restore(ConnectionType connection, bool both = true)
        {
            _connected = both;
            _valkey.ConnectionRestored += Raise.EventWith(
                new ConnectionFailedEventArgs(_valkey, Address, connection, ConnectionFailureType.None, new RedisException(""), "valkey"));
        }

        /// <summary>
        /// Interrupts the connection of the messages for a moment, and waits until the node asked for the drop that follows.
        /// </summary>
        internal async Task FlapAsync()
        {
            Interrupt();
            await RestoreAndLookAsync(ConnectionType.Subscription);

            // The node asks for the drop after its look. Its next look, which needs no drop, shows that it is done.
            await RestoreAndLookAsync(ConnectionType.Interactive);
        }

        private async Task RestoreAndLookAsync(ConnectionType connection)
        {
            int looks = Looks;
            Restore(connection);
            await UntilAsync(() => Looks > looks, "the node to look at its subscription");
        }

        internal static async Task<Node> StartAsync(
            bool replica = false,
            int failedAttempts = 0,
            RedisProtocol protocol = RedisProtocol.Resp2)
        {
            Node node = new(replica, failedAttempts, protocol);
            await node._subscriber.StartAsync(Ct);

            if (failedAttempts == 0)
            {
                await node._subscribed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            }

            return node;
        }

        internal async Task PublishAsync(IEnumerable<CacheInvalidationMessage> messages)
        {
            await _subscribed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            foreach (CacheInvalidationMessage message in messages)
            {
                string payload = JsonSerializer.Serialize(message, FastPersistenceJsonContext.Default.CacheInvalidationMessage);
                Handlers.ForEach(handler => handler(default, payload));
            }
        }

        /// <summary>Sends messages and waits until the node is done with them, which the drop for a last one shows.</summary>
        internal async Task ApplyAsync(IEnumerable<CacheInvalidationMessage> messages)
        {
            CacheInvalidationMessage last = Link("last", ++_applied);
            await PublishAsync(messages);
            await PublishAsync([last]);
            await DroppedAsync(Key(last));
        }

        internal int DropsOf(string what) => Cache.Dropped.Count(dropped => dropped == what);

        /// <summary>Stops the node in the middle of a message, so that the next ones have to wait.</summary>
        internal async Task HoldAtAsync(CacheInvalidationMessage link)
        {
            Cache.Hold();
            await PublishAsync([link]);
            await DroppedAsync(Key(link));
        }

        /// <summary>Moves the clock to the next time at which the node looks for messages to repeat, and lets it finish.</summary>
        internal async Task NextLookAsync()
        {
            await Clock.WaitedForAsync();
            Clock.Advance(CacheInvalidationSubscriber.RepeatInterval);
            await Clock.WaitedForAsync();
        }

        internal Task DroppedAsync(string what) => UntilAsync(() => Cache.Dropped.Contains(what), what + " to be dropped");

        public async ValueTask DisposeAsync()
        {
            Cache.Release();
            await _subscriber.StopAsync(Ct);
            _subscriber.Dispose();
            await _valkey.DisposeAsync();
            await _database.DisposeAsync();
            await _postgres.DisposeAsync();
        }
    }

    /// <summary>Records the keys and the tags that are dropped, in their order.</summary>
    private sealed class RecordingCache : HybridCache
    {
        private TaskCompletionSource? _hold;

        internal ConcurrentQueue<string> Dropped { get; } = new();

        internal Action<string>? Dropping { get; set; }

        internal void Hold() => Volatile.Write(ref _hold, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        internal void Release() => Interlocked.Exchange(ref _hold, null)?.SetResult();

        public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) => DropAsync(key, cancellationToken);

        public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => DropAsync(tag, cancellationToken);

        public override ValueTask<T> GetOrCreateAsync<TState, T>(
            string key,
            TState state,
            Func<TState, CancellationToken, ValueTask<T>> factory,
            HybridCacheEntryOptions? options = null,
            IEnumerable<string>? tags = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public override ValueTask SetAsync<T>(
            string key,
            T value,
            HybridCacheEntryOptions? options = null,
            IEnumerable<string>? tags = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private async ValueTask DropAsync(string what, CancellationToken cancellationToken)
        {
            Dropping?.Invoke(what);
            Dropped.Enqueue(what);

            if (Volatile.Read(ref _hold) is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }
        }
    }

    /// <summary>A clock that moves only when the test says so, and so do its timers.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly Lock _gate = new();
        private readonly List<Alarm> _alarms = [];
        private TimeSpan _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            lock (_gate)
            {
                return _now.Ticks;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Alarm alarm = new(this, () => callback(state));
            _ = alarm.Change(dueTime, period);
            return alarm;
        }

        internal void Advance(TimeSpan by)
        {
            List<Alarm> due;

            lock (_gate)
            {
                _now += by;
                due = _alarms.FindAll(alarm => alarm.At <= _now);
                _ = _alarms.RemoveAll(due.Contains);
            }

            due.ForEach(alarm => alarm.Ring());
        }

        internal bool IsWaitedFor
        {
            get
            {
                lock (_gate)
                {
                    return _alarms.Count > 0;
                }
            }
        }

        /// <summary>Completes when somebody waits for this clock.</summary>
        internal Task WaitedForAsync() => UntilAsync(() => IsWaitedFor, "a wait of the node");

        /// <summary>A timer that rings once. Nothing here uses a period.</summary>
        private sealed class Alarm(ManualClock clock, Action ring) : ITimer
        {
            internal TimeSpan At { get; private set; }

            internal void Ring() => ring();

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock._gate)
                {
                    _ = clock._alarms.Remove(this);

                    if (dueTime != Timeout.InfiniteTimeSpan)
                    {
                        At = clock._now + dueTime;
                        clock._alarms.Add(this);
                    }
                }

                return true;
            }

            public void Dispose() => Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class WarningLogger(ConcurrentQueue<string> warnings) : ILogger<CacheInvalidationSubscriber>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                warnings.Enqueue(formatter(state, exception));
            }
        }
    }
}
