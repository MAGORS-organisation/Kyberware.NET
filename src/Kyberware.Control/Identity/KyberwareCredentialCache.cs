using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

using Kyberware.Control.Configuration;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using StackExchange.Redis;

namespace Kyberware.Control.Identity;

/// <summary>
/// Remembers, for a short window, that a particular presented key verified against a particular key
/// row, with bounded expiry and immediate local plus multi-replica revocation invalidation.
/// </summary>
/// <remarks>
/// <para>
/// Argon2id costs roughly nineteen mebibytes and a couple of passes per verification. That is
/// deliberate - it is what makes a stolen <c>api_keys</c> table useless - but paying it on every
/// request would put tens of milliseconds and a large allocation on every control-plane call, and
/// would hand any authenticated client a memory-exhaustion lever.
/// </para>
/// <para>
/// What is cached is a decision, not a credential. The entry key is a keyed HMAC-SHA-256 of the
/// presented value under an ephemeral process pepper, so the cache cannot be read back into a
/// working key even from process memory; the value is the already-public identity the verification
/// established. Entries are capped by the credential's <c>expires_at</c> as well as the cache
/// window, indexed by key, tenant, and application identifiers for immediate revocation across all
/// replicas via Valkey Pub/Sub, and guarded by a monotonic generation counter against concurrent
/// verification-vs-revocation races.
/// </para>
/// </remarks>
public sealed partial class KyberwareCredentialCache : IDisposable
{
    /// <summary>How many verified decisions the cache holds before evicting the least recent.</summary>
    private const long Capacity = 10_000;

    /// <summary>
    /// Longest wait for one check of another request. A check needs less than one second, but one with a dead connection to the
    /// database can hang for more than one minute. The Web SDK waits 4 seconds for an answer. A check that needs only its calculation
    /// (<see cref="KyberwareKeyCheckGate"/>) does not hang, so this time then starts again.
    /// </summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(2);

    /// <summary>How many checks of other requests a request waits for, until it checks the key itself.</summary>
    private const int MostWaits = 2;

    /// <summary>The result of a check when nobody checked the key.</summary>
    private static readonly object Busy = new();

    /// <summary>Pub/Sub channel carrying key, tenant, and app credential invalidation events.</summary>
    public const string InvalidationChannel = "kyberware:credential:invalidation";

    private readonly MemoryCache _cache;
    private readonly MemoryCache _keyInvalidations;
    private readonly MemoryCache _tenantInvalidations;
    private readonly MemoryCache _appInvalidations;
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, long>> _keyFingerprints = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, long>> _tenantFingerprints = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, long>> _appFingerprints = new();
    private readonly ConcurrentDictionary<string, KeyCheck> _runningChecks = new(StringComparer.Ordinal);
    private readonly TimeSpan _lifetime;
    private readonly TimeProvider _timeProvider;
    private readonly IConnectionMultiplexer? _redis;
    private readonly ILogger<KyberwareCredentialCache> _logger;
    private readonly byte[] _pepper = RandomNumberGenerator.GetBytes(32);
    private long _generation;
    private long _allInvalidatedAt;
    private long _nextEntryId;
    private bool _disposed;

    /// <summary>Creates the cache.</summary>
    /// <param name="options">Identity options carrying the cache window.</param>
    /// <param name="timeProvider">Optional clock used when bounding entries against key expiry.</param>
    /// <param name="redis">Optional Valkey connection multiplexer for cross-replica invalidation.</param>
    /// <param name="logger">Optional logger.</param>
    /// <remarks>
    /// The cache is its own <see cref="MemoryCache"/> rather than the application-wide one, so that
    /// its bound is a property of this class and a flood of authentication attempts cannot evict
    /// anything else the process is caching.
    /// </remarks>
    public KyberwareCredentialCache(
        IOptions<KyberwareIdentityOptions> options,
        TimeProvider? timeProvider = null,
        IConnectionMultiplexer? redis = null,
        ILogger<KyberwareCredentialCache>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _lifetime = TimeSpan.FromSeconds(options.Value.CredentialCacheSeconds);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _redis = redis;
        _logger = logger ?? NullLogger<KyberwareCredentialCache>.Instance;
        _cache = CreateBoundedCache();
        _keyInvalidations = CreateBoundedCache();
        _tenantInvalidations = CreateBoundedCache();
        _appInvalidations = CreateBoundedCache();
    }

    /// <summary>Whether the cache is switched on at all.</summary>
    public bool IsEnabled => _lifetime > TimeSpan.Zero;

    /// <summary>
    /// Captures the current invalidation generation before reading credentials from the backing
    /// store so a concurrent revocation cannot be overwritten by an in-flight verification.
    /// </summary>
    /// <returns>The current invalidation generation token.</returns>
    public long CaptureGeneration() => Volatile.Read(ref _generation);

    /// <summary>How many checks run at this moment.</summary>
    internal int RunningChecks => _runningChecks.Count;

    /// <summary>
    /// Checks a key and remembers a success. The requests that arrive with the same key during the check wait for its result.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Many phones share one network, and a network has only a few attempts. When their SDK key is not in the cache anymore, their
    /// requests come at the same moment. If each of them started a check, a correct key would be refused.
    /// </para>
    /// <para>
    /// The other requests take only a success. A different end can have its reason in the first request, for example no attempt
    /// left for its network. Thus each of them then checks the key itself. When the check hangs, only one of them starts a new one,
    /// and the others wait for it. Their waits end at the same moment, so they would use up the attempts too.
    /// </para>
    /// <para>
    /// The check and all requests that wait for it take one place of <see cref="KyberwareKeyCheckGate"/> together. When this replica is
    /// too busy for the check, it is too busy for each of them.
    /// </para>
    /// </remarks>
    /// <typeparam name="TCandidate">Type of the row behind the key.</typeparam>
    /// <param name="scheme">Authentication scheme.</param>
    /// <param name="presentedKey">The key as received. Never stored.</param>
    /// <param name="check">Checks the key.</param>
    /// <param name="cancellationToken">Ends when the client of this request hangs up.</param>
    /// <returns>What the check found.</returns>
    public async Task<KeyCheckResult<TCandidate>> CheckOnceAsync<TCandidate>(
        string scheme,
        string presentedKey,
        Func<KeyCheck, CancellationToken, Task<KeyCheckResult<TCandidate>>> check,
        CancellationToken cancellationToken)
        where TCandidate : class, IKeyCandidate
    {
        ArgumentNullException.ThrowIfNull(check);

        string fingerprint = Fingerprint(scheme, presentedKey);
        KeyCheck own = new();
        KeyCheck running = _runningChecks.GetOrAdd(fingerprint, own);
        using CancellationTokenRegistration hangUp = cancellationToken.UnsafeRegister(static check => ((KeyCheck)check!).Leave(), own);

        for (int waits = 1; running != own; waits++)
        {
            bool hangs = false;

            try
            {
                switch (await WaitForAsync(running, cancellationToken))
                {
                    case TCandidate shared:
                        return new KeyCheckResult<TCandidate>(shared);
                    case object end when end == Busy:
                        return new KeyCheckResult<TCandidate>(Candidate: null, IsBusy: true);
                }
            }
            catch (TimeoutException)
            {
                hangs = true;
            }

            if (!hangs || waits == MostWaits)
            {
                return await CheckAsync(CaptureGeneration(), cancellationToken);
            }

            running = _runningChecks.TryUpdate(fingerprint, own, running) ? own : _runningChecks.GetOrAdd(fingerprint, own);
        }

        KeyCheckResult<TCandidate> result = default;
        long generation = CaptureGeneration();

        try
        {
            // Others can wait for this check, so it does not end when the client of this request hangs up.
            result = await CheckAsync(generation, CancellationToken.None);

            return result;
        }
        finally
        {
            // In this order: a request that comes after a revocation must not find the check from before it. When this check took
            // too long, the entry can belong to a newer one.
            _ = _runningChecks.TryRemove(KeyValuePair.Create(fingerprint, own));
            own.Result.SetResult(result switch
            {
                // When each client hung up, the check left the queue. This is no answer for a client that comes at this moment.
                { IsBusy: true } when !own.Abandoned.IsCancellationRequested => Busy,
                { Candidate: { } row } when !WasInvalidatedAfter(row.KeyId, row.TenantId, row.OwnerApp, generation) => row,
                _ => null,
            });
        }

        async Task<KeyCheckResult<TCandidate>> CheckAsync(long snapshotGeneration, CancellationToken token)
        {
            // Another check can have ended after this request looked into the cache.
            if (TryGet(scheme, presentedKey, out TCandidate? known))
            {
                return new KeyCheckResult<TCandidate>(known);
            }

            KeyCheckResult<TCandidate> found = await check(own, token);

            // A second check of this key can have had a success during the wait for a place.
            if (found.IsBusy && TryGet(scheme, presentedKey, out known))
            {
                return new KeyCheckResult<TCandidate>(known);
            }

            if (found.Candidate is { } row)
            {
                Set(
                    scheme,
                    presentedKey,
                    row,
                    row.KeyId,
                    row.TenantId,
                    row.ExpiresAt,
                    row.OwnerApp,
                    snapshotGeneration);
            }

            return found;
        }
    }

    /// <summary>Waits for the result of the check of another request.</summary>
    /// <exception cref="TimeoutException">The check hangs.</exception>
    private async Task<object?> WaitForAsync(KeyCheck running, CancellationToken cancellationToken)
    {
        running.Join();

        try
        {
            while (true)
            {
                try
                {
                    return await running.Result.Task.WaitAsync(LongestWait, _timeProvider, cancellationToken);
                }
                catch (TimeoutException) when (running.IsAtGate)
                {
                    // The queue has a longest wait of its own, so this ends.
                }
            }
        }
        finally
        {
            running.Leave();
        }
    }

    /// <summary>Looks up a previously verified decision.</summary>
    /// <typeparam name="TValue">Type of the cached identity.</typeparam>
    /// <param name="scheme">Authentication scheme, so the two key kinds never share an entry.</param>
    /// <param name="presentedKey">The key as received. Never stored.</param>
    /// <param name="value">The cached identity, when present.</param>
    /// <returns><see langword="true"/> on a hit.</returns>
    public bool TryGet<TValue>(string scheme, string presentedKey, out TValue? value)
        where TValue : class
    {
        if (!IsEnabled || _disposed)
        {
            value = null;
            return false;
        }

        if (_cache.TryGetValue(Fingerprint(scheme, presentedKey), out object? cached)
            && cached is TValue typed)
        {
            value = typed;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>Records a successful verification for an unbound credential decision.</summary>
    /// <typeparam name="TValue">Type of the identity to cache.</typeparam>
    /// <param name="scheme">Authentication scheme.</param>
    /// <param name="presentedKey">The key as received. Never stored.</param>
    /// <param name="value">The identity the verification established.</param>
    public void Set<TValue>(string scheme, string presentedKey, TValue value)
        where TValue : class
        => Set(scheme, presentedKey, value, Guid.Empty, Guid.Empty);

    /// <summary>
    /// Records a successful verification indexed by credential, tenant, and optional app identifier,
    /// bounded by <paramref name="expiresAt"/> and guarded against concurrent invalidation.
    /// </summary>
    /// <typeparam name="TValue">Type of the identity to cache.</typeparam>
    /// <param name="scheme">Authentication scheme.</param>
    /// <param name="presentedKey">The key as received. Never stored.</param>
    /// <param name="value">The identity the verification established.</param>
    /// <param name="keyId">Key row identifier for targeted invalidation.</param>
    /// <param name="tenantId">Tenant identifier for tenant-wide invalidation.</param>
    /// <param name="expiresAt">Optional credential expiry timestamp.</param>
    /// <param name="appId">Optional owning application identifier for SDK keys.</param>
    /// <param name="snapshotGeneration">
    /// Generation captured via <see cref="CaptureGeneration"/> prior to reading the store.
    /// </param>
    public void Set<TValue>(
        string scheme,
        string presentedKey,
        TValue value,
        Guid keyId,
        Guid tenantId,
        DateTimeOffset? expiresAt = null,
        Guid? appId = null,
        long? snapshotGeneration = null)
        where TValue : class
    {
        ArgumentNullException.ThrowIfNull(value);

        if (!IsEnabled || _disposed)
        {
            return;
        }

        if (snapshotGeneration is long captured && WasInvalidatedAfter(keyId, tenantId, appId, captured))
        {
            return;
        }

        TimeSpan effectiveLifetime = _lifetime;

        if (expiresAt is DateTimeOffset expiry)
        {
            TimeSpan remaining = expiry - _timeProvider.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            if (remaining < effectiveLifetime)
            {
                effectiveLifetime = remaining;
            }
        }

        string cacheKey = Fingerprint(scheme, presentedKey);
        long entryId = Interlocked.Increment(ref _nextEntryId);

        TrackFingerprint(_keyFingerprints, keyId, cacheKey, entryId);
        TrackFingerprint(_tenantFingerprints, tenantId, cacheKey, entryId);

        if (appId is Guid aid && aid != Guid.Empty)
        {
            TrackFingerprint(_appFingerprints, aid, cacheKey, entryId);
        }

        var entryOptions = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = effectiveLifetime,
            Size = 1,
        };

        entryOptions.RegisterPostEvictionCallback((evictedKey, _, _, _) =>
        {
            if (evictedKey is string evictedString)
            {
                UntrackFingerprint(_keyFingerprints, keyId, evictedString, entryId);
                UntrackFingerprint(_tenantFingerprints, tenantId, evictedString, entryId);

                if (appId is Guid evictedApp && evictedApp != Guid.Empty)
                {
                    UntrackFingerprint(_appFingerprints, evictedApp, evictedString, entryId);
                }
            }
        });

        _cache.Set(cacheKey, value, entryOptions);

        // Re-check after Set in case an invalidation ran concurrently with index registration.
        if (snapshotGeneration is long afterSet && WasInvalidatedAfter(keyId, tenantId, appId, afterSet))
        {
            _cache.Remove(cacheKey);
        }
    }

    /// <summary>Invalidates all cached entries for a specific API or SDK key locally.</summary>
    /// <param name="keyId">Revoked key identifier.</param>
    public void InvalidateKey(Guid keyId)
    {
        if (keyId == Guid.Empty || _disposed)
        {
            return;
        }

        RecordInvalidation(_keyInvalidations, keyId);
        RemoveTrackedFingerprints(_keyFingerprints, keyId);
    }

    /// <summary>
    /// Invalidates all cached entries for a specific key locally and broadcasts the invalidation
    /// across replicas via Valkey Pub/Sub when configured.
    /// </summary>
    /// <param name="keyId">Revoked key identifier.</param>
    public ValueTask InvalidateKeyAsync(Guid keyId)
    {
        InvalidateKey(keyId);
        return PublishInvalidationAsync("key", keyId);
    }

    /// <summary>Invalidates all cached credentials belonging to a tenant locally.</summary>
    /// <param name="tenantId">Tenant identifier.</param>
    public void InvalidateTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty || _disposed)
        {
            return;
        }

        RecordInvalidation(_tenantInvalidations, tenantId);
        RemoveTrackedFingerprints(_tenantFingerprints, tenantId);
    }

    /// <summary>
    /// Invalidates all cached credentials for a tenant locally and broadcasts across replicas.
    /// </summary>
    /// <param name="tenantId">Tenant identifier.</param>
    public ValueTask InvalidateTenantAsync(Guid tenantId)
    {
        InvalidateTenant(tenantId);
        return PublishInvalidationAsync("tenant", tenantId);
    }

    /// <summary>Invalidates all cached SDK keys belonging to a deleted application locally.</summary>
    /// <param name="appId">Application identifier.</param>
    public void InvalidateApp(Guid appId)
    {
        if (appId == Guid.Empty || _disposed)
        {
            return;
        }

        RecordInvalidation(_appInvalidations, appId);
        RemoveTrackedFingerprints(_appFingerprints, appId);
    }

    /// <summary>
    /// Invalidates all cached SDK keys for a deleted application locally and across replicas.
    /// </summary>
    /// <param name="appId">Application identifier.</param>
    public ValueTask InvalidateAppAsync(Guid appId)
    {
        InvalidateApp(appId);
        return PublishInvalidationAsync("app", appId);
    }

    /// <summary>
    /// Invalidates every cached credential of this replica, and every verification that is running. For the time after
    /// an interruption, when nobody knows which invalidations were lost.
    /// </summary>
    public void InvalidateAll()
    {
        if (_disposed)
        {
            return;
        }

        Volatile.Write(ref _allInvalidatedAt, Interlocked.Increment(ref _generation));
        _cache.Clear();
    }

    private static MemoryCache CreateBoundedCache() =>
        new(Microsoft.Extensions.Options.Options.Create(
            new MemoryCacheOptions { SizeLimit = Capacity }));

    private void RecordInvalidation(MemoryCache tombstones, Guid id)
    {
        long gen = Interlocked.Increment(ref _generation);
        TimeSpan tombstoneTtl = (_lifetime > TimeSpan.Zero ? _lifetime : TimeSpan.FromMinutes(1))
            + TimeSpan.FromSeconds(10);

        tombstones.Set(
            id,
            gen,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = tombstoneTtl,
                Size = 1,
            });
    }

    private bool WasInvalidatedAfter(Guid keyId, Guid tenantId, Guid? appId, long snapshotGeneration) =>
        Volatile.Read(ref _allInvalidatedAt) > snapshotGeneration
        || (keyId != Guid.Empty && WasTargetInvalidatedAfter(_keyInvalidations, keyId, snapshotGeneration))
        || (tenantId != Guid.Empty && WasTargetInvalidatedAfter(_tenantInvalidations, tenantId, snapshotGeneration))
        || (appId is Guid aid && aid != Guid.Empty && WasTargetInvalidatedAfter(_appInvalidations, aid, snapshotGeneration));

    private static bool WasTargetInvalidatedAfter(MemoryCache tombstones, Guid id, long snapshotGeneration) =>
        tombstones.TryGetValue(id, out object? raw) && raw is long gen && gen > snapshotGeneration;

    private static void TrackFingerprint(
        ConcurrentDictionary<Guid, ConcurrentDictionary<string, long>> index,
        Guid scopeId,
        string cacheKey,
        long entryId)
    {
        if (scopeId == Guid.Empty)
        {
            return;
        }

        ConcurrentDictionary<string, long> set = index.GetOrAdd(
            scopeId,
            static _ => new ConcurrentDictionary<string, long>(StringComparer.Ordinal));

        set[cacheKey] = entryId;
    }

    private static void UntrackFingerprint(
        ConcurrentDictionary<Guid, ConcurrentDictionary<string, long>> index,
        Guid scopeId,
        string cacheKey,
        long entryId)
    {
        if (scopeId == Guid.Empty || !index.TryGetValue(scopeId, out ConcurrentDictionary<string, long>? set))
        {
            return;
        }

        set.TryRemove(new KeyValuePair<string, long>(cacheKey, entryId));

        if (set.IsEmpty)
        {
            index.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<string, long>>(scopeId, set));
        }
    }

    private void RemoveTrackedFingerprints(
        ConcurrentDictionary<Guid, ConcurrentDictionary<string, long>> index,
        Guid scopeId)
    {
        if (!index.TryRemove(scopeId, out ConcurrentDictionary<string, long>? set))
        {
            return;
        }

        foreach (string cacheKey in set.Keys)
        {
            _cache.Remove(cacheKey);
        }
    }

    /// <summary>Tells the other replicas. The caller has stored the change, so a failure is only a warning.</summary>
    private async ValueTask PublishInvalidationAsync(string kind, Guid id)
    {
        if (_redis is null || id == Guid.Empty)
        {
            return;
        }

        try
        {
            // Also without a connection: the client then keeps the message until its connection is back, or until its
            // time limit.
            string payload = string.Create(CultureInfo.InvariantCulture, $"{kind}:{id:D}");
            _ = await _redis.GetSubscriber().PublishAsync(RedisChannel.Literal(InvalidationChannel), payload);
        }
        catch (Exception exception)
        {
            LogNotTold(_logger, exception, kind, id, (long)_lifetime.TotalSeconds);
        }
    }

    [LoggerMessage(
        EventId = 5904,
        Level = LogLevel.Warning,
        Message = "The change is stored, but the other replicas could not be told about the credentials of the {Kind} {Id}. "
            + "They can accept them for {Seconds} s at most.")]
    private static partial void LogNotTold(ILogger logger, Exception exception, string kind, Guid id, long seconds);

    /// <summary>
    /// Derives the cache key: HMAC-SHA-256 of the presented value under a per-process random pepper.
    /// </summary>
    /// <param name="scheme">Authentication scheme.</param>
    /// <param name="presentedKey">The key as received.</param>
    /// <returns>An opaque, non-reversible cache key.</returns>
    private string Fingerprint(string scheme, string presentedKey)
    {
        Span<byte> digest = stackalloc byte[32];
        byte[] material = Encoding.UTF8.GetBytes(string.Concat(scheme, " ", presentedKey));

        try
        {
            HMACSHA256.HashData(_pepper, material, digest);
            return Convert.ToHexStringLower(digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(material);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CryptographicOperations.ZeroMemory(_pepper);
        _cache.Dispose();
        _keyInvalidations.Dispose();
        _tenantInvalidations.Dispose();
        _appInvalidations.Dispose();
    }
}
