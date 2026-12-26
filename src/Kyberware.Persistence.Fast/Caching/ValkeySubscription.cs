using Microsoft.Extensions.Logging;

using StackExchange.Redis;

namespace Kyberware.Persistence.Fast.Caching;

/// <summary>
/// Listens to one Pub/Sub channel of Valkey, and tells its owner about each time in which it did not listen.
/// </summary>
/// <remarks>
/// Valkey keeps no message for a client that does not listen. After an interruption, the owner does not know which
/// messages it missed. So it must drop everything that a lost message could have been about.
/// </remarks>
public sealed partial class ValkeySubscription
{
    private readonly IConnectionMultiplexer _valkey;
    private readonly RedisChannel _channel;
    private readonly string _name;
    private readonly Action<RedisValue> _received;
    private readonly Action _missed;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    /// <summary>The connection of the messages was interrupted, and it is not certain yet that the client is subscribed.</summary>
    private bool _interrupted;

    /// <summary>Completes when a connection to Valkey is back.</summary>
    private TaskCompletionSource _restored = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Creates the subscription. It starts with <see cref="RunAsync"/>.</summary>
    /// <param name="valkey">The shared connection.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="name">What the log calls it, for example <c>Cache invalidation</c>.</param>
    /// <param name="received">Gets each message. It must not wait, because the next message waits for it.</param>
    /// <param name="missed">Is called after messages can have been lost, and not before the client is subscribed again.</param>
    /// <param name="timeProvider">Clock of the waits.</param>
    /// <param name="logger">Logger of the owner.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public ValkeySubscription(
        IConnectionMultiplexer valkey,
        string channel,
        string name,
        Action<RedisValue> received,
        Action missed,
        TimeProvider timeProvider,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(valkey);
        ArgumentException.ThrowIfNullOrEmpty(channel);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(received);
        ArgumentNullException.ThrowIfNull(missed);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _valkey = valkey;
        _channel = RedisChannel.Literal(channel);
        _name = name;
        _received = received;
        _missed = missed;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Listens until the host stops.</summary>
    /// <param name="stoppingToken">Ends the subscription. This is not an error.</param>
    /// <returns>A task that completes after the end of the subscription.</returns>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        _valkey.ConnectionRestored += OnConnectionRestored;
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
                subscriber = _valkey.GetSubscriber();

                // After an attempt that failed, the client keeps the handler, and subscribes by itself when the connection
                // is back. One more handler for each attempt would get each message as well.
                if (subscriber.SubscribedEndpoint(_channel) is null)
                {
                    await subscriber.UnsubscribeAsync(_channel);
                    await subscriber.SubscribeAsync(_channel, (_, message) => _received(message));
                }

                subscribed = true;
                attempt = 0;

                // Not before the client is subscribed: a change between the drop and the subscription would be lost.
                if (interrupted)
                {
                    _missed();
                }

                await restored.Task.WaitAsync(stoppingToken);

                // The client can subscribe only with both of its connections, and they do not come back together.
                while (!subscriber.IsConnected(_channel))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), _timeProvider, stoppingToken);
                }
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                // Also when the stop came while a (re)subscription was in flight: Valkey that answers late, or not at
                // all, is not a failure of the service and must not fault the shutdown.
                break;
            }
            catch (Exception exception)
            {
                Volatile.Write(ref _interrupted, true);
                attempt++;
                TimeSpan delay = TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(attempt - 1, 5)));
                LogRetry(_logger, exception, _name, delay.TotalSeconds);

                await Task.WhenAny(Task.Delay(delay, _timeProvider, stoppingToken), restored.Task);
            }
            finally
            {
                if (subscribed && subscriber is not null && stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        await subscriber.UnsubscribeAsync(_channel);
                    }
                    catch
                    {
                        // Best effort: the process ends anyway.
                    }
                }
            }
        }

        _valkey.ConnectionRestored -= OnConnectionRestored;
    }

    private void OnConnectionRestored(object? sender, ConnectionFailedEventArgs connection)
    {
        // The messages have a connection of their own. Only with RESP3, the client has one connection for everything.
        if (connection.ConnectionType == ConnectionType.Subscription
            || _valkey.GetServer(connection.EndPoint!).Protocol == RedisProtocol.Resp3)
        {
            Volatile.Write(ref _interrupted, true);
        }

        _ = Volatile.Read(ref _restored).TrySetResult();
    }

    [LoggerMessage(
        EventId = 5402,
        Level = LogLevel.Warning,
        Message = "{Subscription} subscriber connection failed; retrying in {DelaySeconds}s.")]
    private static partial void LogRetry(ILogger logger, Exception exception, string subscription, double delaySeconds);
}
