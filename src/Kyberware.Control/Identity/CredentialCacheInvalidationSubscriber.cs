using Kyberware.Persistence.Fast.Caching;

using StackExchange.Redis;

namespace Kyberware.Control.Identity;

/// <summary>
/// Drops cached credentials when another replica of the control plane revokes a key, deletes an app, or suspends or
/// deletes a tenant.
/// </summary>
/// <remarks>
/// Valkey keeps no message for a replica that does not listen. So a replica that is subscribed again after an
/// interruption drops all its cached credentials. This costs one verification for each key that is in use, as at the
/// end of <c>CredentialCacheSeconds</c>.
/// </remarks>
public sealed partial class CredentialCacheInvalidationSubscriber : BackgroundService
{
    private readonly KyberwareCredentialCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly IConnectionMultiplexer? _redis;
    private readonly ILogger<CredentialCacheInvalidationSubscriber> _logger;

    /// <summary>Creates the subscriber.</summary>
    /// <param name="cache">Local credential verification cache.</param>
    /// <param name="timeProvider">Clock of the waits between two attempts.</param>
    /// <param name="logger">Subscriber logger.</param>
    /// <param name="redis">Optional Valkey connection multiplexer.</param>
    public CredentialCacheInvalidationSubscriber(
        KyberwareCredentialCache cache,
        TimeProvider timeProvider,
        ILogger<CredentialCacheInvalidationSubscriber> logger,
        IConnectionMultiplexer? redis = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _cache = cache;
        _timeProvider = timeProvider;
        _logger = logger;
        _redis = redis;
    }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        _redis is null
            ? Task.CompletedTask
            : new ValkeySubscription(
                _redis,
                KyberwareCredentialCache.InvalidationChannel,
                "Credential cache invalidation",
                message => ApplyMessage((string?)message),
                DropAll,
                _timeProvider,
                _logger).RunAsync(stoppingToken);

    internal void ApplyMessage(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return;
        }

        int colon = payload.IndexOf(':');
        if (colon <= 0 || !Guid.TryParse(payload.AsSpan(colon + 1), out Guid id))
        {
            return;
        }

        ReadOnlySpan<char> kind = payload.AsSpan(0, colon);

        if (kind.Equals("key", StringComparison.Ordinal))
        {
            _cache.InvalidateKey(id);
        }
        else if (kind.Equals("tenant", StringComparison.Ordinal))
        {
            _cache.InvalidateTenant(id);
        }
        else if (kind.Equals("app", StringComparison.Ordinal))
        {
            _cache.InvalidateApp(id);
        }
    }

    private void DropAll()
    {
        LogDropAll(_logger);
        _cache.InvalidateAll();
    }

    [LoggerMessage(
        EventId = 5905,
        Level = LogLevel.Warning,
        Message = "No subscription to credential invalidations for some time; this replica drops all its cached credentials.")]
    private static partial void LogDropAll(ILogger logger);
}
