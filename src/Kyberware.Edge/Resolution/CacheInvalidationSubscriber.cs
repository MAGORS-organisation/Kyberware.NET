using System.Text.Json;
using System.Threading.Channels;

using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Data;

using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using StackExchange.Redis;

namespace Kyberware.Edge.Resolution;

/// <summary>
/// Background service that subscribes to Valkey pub/sub channel <c>kyberware:cache:invalidation</c>
/// and invalidates local L1 cache entries across edge replicas.
/// </summary>
/// <remarks>
/// <para>
/// The messages of all tenants wait in one queue, and none may be lost without an effect. So an equal message waits
/// only once, and when the queue is full all the same, the node drops every cached entry. It does the same when it is
/// subscribed again after an interruption, because Valkey keeps no message for a node that does not listen.
/// </para>
/// <para>
/// With a PostgreSQL read replica, a visitor can come after the message but before the replica has the change. The
/// node then puts the old values into both cache levels again, and all nodes use them until the entry expires. So the
/// node applies each message a second time, 3 to 6 seconds later.
/// </para>
/// </remarks>
public sealed class CacheInvalidationSubscriber : BackgroundService
{
    /// <summary>How many different messages can wait at the same time.</summary>
    internal const int QueueCapacity = 4096;

    /// <summary>The shortest time from one drop of every entry to the next.</summary>
    internal static readonly TimeSpan DropAllInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The shortest time from the first application of a message to the second. It is longer than a healthy replica is
    /// behind, which is less than a second, and it is short, because the old values can be in use until then.
    /// </summary>
    internal static readonly TimeSpan RepeatInterval = TimeSpan.FromSeconds(3);

    // Why the node drops every entry. The operator sees the load on PostgreSQL that follows, and needs the reason.
    private static readonly string TooManyMessages = $"More than {QueueCapacity} different cache invalidations at the same time";
    private const string NoSubscription = "No subscription to cache invalidations for some time";
    private const string LateReplica = "The read replica can get a change late";

    /// <summary>Takes the place of lost messages, because nobody knows which entries they were about.</summary>
    private static readonly CacheInvalidationMessage Everything = new("*");

    private readonly HybridCache _cache;
    private readonly bool _readsReplica;
    private readonly IConnectionMultiplexer? _redis;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CacheInvalidationSubscriber> _logger;

    // The queue keeps the order, and the set finds an equal message. They change together, under the lock.
    private readonly Lock _gate = new();
    private readonly HashSet<CacheInvalidationMessage> _waiting = [];
    private readonly Channel<CacheInvalidationMessage> _queue = Channel.CreateBounded<CacheInvalidationMessage>(
        new BoundedChannelOptions(QueueCapacity) { SingleReader = true });

    /// <summary>Why messages were lost, until the next drop of every entry.</summary>
    private string? _lost;

    /// <summary>The connection of the messages was interrupted, and it is not certain yet that the node is subscribed.</summary>
    private bool _interrupted;

    /// <summary>Completes when a connection to Valkey is back.</summary>
    private TaskCompletionSource _restored = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The messages since the last look of <see cref="RepeatAsync"/>. Only with a read replica.</summary>
    private HashSet<CacheInvalidationMessage> _applied = [];

    /// <summary>Creates the subscriber.</summary>
    public CacheInvalidationSubscriber(
        HybridCache cache,
        KyberwareReadDataSource readDataSource,
        TimeProvider timeProvider,
        ILogger<CacheInvalidationSubscriber> logger,
        IConnectionMultiplexer? redis = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(readDataSource);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _cache = cache;
        _readsReplica = readDataSource.IsReplica;
        _timeProvider = timeProvider;
        _logger = logger;
        _redis = redis;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_redis is null)
        {
            return;
        }

        Task consumerTask = _readsReplica
            ? Task.WhenAll(DrainQueueAsync(stoppingToken), RepeatAsync(stoppingToken))
            : DrainQueueAsync(stoppingToken);

        RedisChannel channel = RedisChannel.Literal(LinkCacheInvalidator.InvalidationChannel);
        _redis.ConnectionRestored += OnConnectionRestored;
        int attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            ISubscriber? subscriber = null;
            bool subscribed = false;

            // Before the look at the subscription, so that an interruption after it leads to one more turn.
            var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _restored, restored);
            bool interrupted = Interlocked.Exchange(ref _interrupted, false);

            try
            {
                subscriber = _redis.GetSubscriber();

                // After an attempt that failed, the client keeps the handler, and subscribes by itself when the connection
                // is back. One more handler for each attempt would get each message as well.
                if (subscriber.SubscribedEndpoint(channel) is null)
                {
                    await subscriber.UnsubscribeAsync(channel);
                    await subscriber.SubscribeAsync(channel, (_, message) => Receive(message));
                }

                subscribed = true;
                attempt = 0;

                // Not before the node is subscribed: a change between the drop and the subscription would be lost.
                if (interrupted)
                {
                    RequestDrop(NoSubscription);
                }

                await restored.Task.WaitAsync(stoppingToken);

                // The client can subscribe only with both of its connections, and they do not come back together.
                while (!subscriber.IsConnected(channel))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), _timeProvider, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    // Stopping while a (re)subscription was still in flight: Valkey answering late,
                    // or not at all, is not a failure of the edge and must not fault the shutdown.
                    break;
                }

                Volatile.Write(ref _interrupted, true);
                attempt++;
                TimeSpan delay = TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(attempt - 1, 5)));
                _logger.LogWarning(
                    ex,
                    "Cache invalidation subscriber connection failed; retrying in {DelaySeconds}s.",
                    delay.TotalSeconds);

                await Task.WhenAny(Task.Delay(delay, _timeProvider, stoppingToken), restored.Task);
            }
            finally
            {
                if (subscribed && subscriber is not null && stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        await subscriber.UnsubscribeAsync(channel);
                    }
                    catch
                    {
                        // Best-effort unsubscribe during shutdown.
                    }
                }
            }
        }

        _redis.ConnectionRestored -= OnConnectionRestored;
        _queue.Writer.TryComplete();
        await consumerTask;
    }

    private void OnConnectionRestored(object? sender, ConnectionFailedEventArgs connection)
    {
        // The messages have a connection of their own. Only with RESP3, the client has one connection for everything.
        if (connection.ConnectionType == ConnectionType.Subscription
            || _redis!.GetServer(connection.EndPoint!).Protocol == RedisProtocol.Resp3)
        {
            Volatile.Write(ref _interrupted, true);
        }

        _ = Volatile.Read(ref _restored).TrySetResult();
    }

    private void Receive(RedisValue payload)
    {
        if (payload.IsNullOrEmpty)
        {
            return;
        }

        try
        {
            CacheInvalidationMessage? message = JsonSerializer.Deserialize(
                (string)payload!,
                FastPersistenceJsonContext.Default.CacheInvalidationMessage);

            if (message is not null)
            {
                Enqueue(message);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ignoring malformed cache invalidation payload from pub/sub");
        }
    }

    private void Enqueue(CacheInvalidationMessage message)
    {
        lock (_gate)
        {
            // An equal message that waits is applied later than now, so it also covers this change.
            if (_waiting.Add(message) && !_queue.Writer.TryWrite(message))
            {
                _ = _waiting.Remove(message);
                _lost ??= TooManyMessages;
            }
        }
    }

    /// <summary>Lets the loop of the queue drop every entry.</summary>
    private void RequestDrop(string reason)
    {
        lock (_gate)
        {
            _lost ??= reason;

            // Only a message wakes the loop. A full queue has enough of them.
            _ = _queue.Writer.TryWrite(Everything);
        }
    }

    private async Task DrainQueueAsync(CancellationToken stoppingToken)
    {
        long? droppedAll = null;

        try
        {
            await foreach (CacheInvalidationMessage message in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                if (TryTake(message))
                {
                    await ApplyAsync(message, stoppingToken);
                    Remember(message);
                    continue;
                }

                // After a drop of every entry, the next visitor of each link waits for PostgreSQL. A tenant that floods
                // the queue without end must not cause this all the time. The next drop covers what arrives until then.
                if (droppedAll is { } last && DropAllInterval - _timeProvider.GetElapsedTime(last) is { Ticks: > 0 } rest)
                {
                    await Task.Delay(rest, _timeProvider, stoppingToken);
                }

                LogDrop(EmptyQueue());
                await ApplyAsync(Everything, stoppingToken);
                Remember(Everything);
                droppedAll = _timeProvider.GetTimestamp();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>Ends the wait of a message.</summary>
    /// <returns><see langword="false"/> when messages were lost, so that this one is not enough.</returns>
    private bool TryTake(CacheInvalidationMessage message)
    {
        lock (_gate)
        {
            // Before it is applied: an equal message that arrives from now on is about a newer change.
            _ = _waiting.Remove(message);
            return _lost is null;
        }
    }

    /// <summary>Removes every message that waits. The drop of every entry that follows covers them.</summary>
    /// <returns>Why messages were lost.</returns>
    private string EmptyQueue()
    {
        lock (_gate)
        {
            while (_queue.Reader.TryRead(out _))
            {
            }

            _waiting.Clear();
            string reason = _lost!;
            _lost = null;
            return reason;
        }
    }

    private void LogDrop(string reason) => _logger.LogWarning("{Reason}; this node drops all its cached entries.", reason);

    private void Remember(CacheInvalidationMessage message)
    {
        if (!_readsReplica)
        {
            return;
        }

        lock (_gate)
        {
            if (_applied.Count >= QueueCapacity)
            {
                _applied.Clear();
                _ = _applied.Add(Everything);
            }

            _ = _applied.Add(message);
        }
    }

    /// <summary>
    /// Applies each message a second time. A task of its own, so that no new message waits for it.
    /// </summary>
    private async Task RepeatAsync(CancellationToken stoppingToken)
    {
        HashSet<CacheInvalidationMessage> due = [];

        try
        {
            while (true)
            {
                await Task.Delay(RepeatInterval, _timeProvider, stoppingToken);

                HashSet<CacheInvalidationMessage> next;

                lock (_gate)
                {
                    next = _applied;
                    _applied = [];
                }

                // Applied once more in the last interval, so the second application of that one is enough.
                due.ExceptWith(next);

                foreach (CacheInvalidationMessage message in due)
                {
                    if (message == Everything)
                    {
                        LogDrop(LateReplica);
                    }

                    await ApplyAsync(message, stoppingToken);
                }

                due = next;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task ApplyAsync(CacheInvalidationMessage msg, CancellationToken stoppingToken)
    {
        try
        {
            if (msg == Everything)
            {
                await _cache.RemoveByTagAsync("*", stoppingToken);
            }
            else if (string.Equals(msg.Type, "link", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(msg.Host)
                && !string.IsNullOrEmpty(msg.Slug))
            {
                await _cache.RemoveAsync(LinkCacheKeys.Link(msg.Host, msg.Slug), stoppingToken);
            }
            else if (string.Equals(msg.Type, "host", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(msg.Host))
            {
                await _cache.RemoveByTagAsync(LinkCacheKeys.HostTag(msg.Host), stoppingToken);
                await _cache.RemoveAsync(
                    [
                        LinkCacheKeys.Domain(msg.Host),
                        LinkCacheKeys.Aasa(msg.Host),
                        LinkCacheKeys.AssetLinks(msg.Host),
                    ],
                    stoppingToken);
            }
            else if (string.Equals(msg.Type, "tenant", StringComparison.Ordinal)
                && msg.TenantId.HasValue)
            {
                await _cache.RemoveByTagAsync(LinkCacheKeys.TenantTag(msg.TenantId.Value), stoppingToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            // The cache removes the entry from this node first, and only then from Valkey, so this node is up to date.
            _logger.LogWarning(ex, "This node applied a cache invalidation, but could not write it to Valkey.");
        }
    }
}
