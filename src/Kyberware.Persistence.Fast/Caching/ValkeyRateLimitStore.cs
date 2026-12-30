using System.Globalization;

using Microsoft.Extensions.Logging;

using StackExchange.Redis;

namespace Kyberware.Persistence.Fast.Caching;

/// <summary>
/// Outcome of an atomic rate limit check in Valkey.
/// </summary>
/// <param name="IsAcquired"><see langword="true"/> when the permit(s) were granted.</param>
/// <param name="Remaining">Approximate permits left in the current window or bucket.</param>
/// <param name="RetryAfter">Suggested wait duration before retrying when denied.</param>
public readonly record struct ValkeyRateLimitDecision(
    bool IsAcquired,
    long Remaining,
    TimeSpan? RetryAfter);

/// <summary>Outcome of <see cref="ValkeyRateLimitStore.TryAcquireOrBanAsync"/>.</summary>
/// <param name="IsAcquired"><see langword="true"/> when the member had a token. Otherwise, it has a ban now.</param>
/// <param name="IsGroupBanned"><see langword="true"/> when its whole group has a ban now too.</param>
public readonly record struct ValkeyBudgetDecision(bool IsAcquired, bool IsGroupBanned);

/// <summary>
/// Shared distributed rate-limit and shadow-ban store backed by Valkey atomic Lua scripts
/// (<see cref="IConnectionMultiplexer"/>), with automatic circuit-breaker fallback to in-process
/// limiters when Valkey is unconfigured, disconnected, or failing.
/// </summary>
public sealed partial class ValkeyRateLimitStore
{
    internal const string KeyPrefix = "kyberware:rl:";
    internal const string BanKeyPrefix = "kyberware:rl:ban:";

    /// <summary>
    /// Longest wait for one answer. The client of the control plane itself waits 5 s, so that a message to the edge nodes
    /// arrives, and a request must not wait for that long only to be counted.
    /// </summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(5);

    private const string FixedWindowScript = """
        local limit = tonumber(ARGV[1])
        local windowMs = tonumber(ARGV[2])
        local cost = tonumber(ARGV[3])
        local current = tonumber(redis.call('GET', KEYS[1]) or '0')
        if current + cost > limit then
          local pttl = redis.call('PTTL', KEYS[1])
          if pttl < 0 then pttl = windowMs end
          return { 0, math.max(0, limit - current), math.max(1000, pttl) }
        end
        local updated = redis.call('INCRBY', KEYS[1], cost)
        if updated == cost then
          redis.call('PEXPIRE', KEYS[1], windowMs)
        else
          local pttl = redis.call('PTTL', KEYS[1])
          if pttl < 0 then redis.call('PEXPIRE', KEYS[1], windowMs) end
        end
        local pttl = redis.call('PTTL', KEYS[1])
        return { 1, math.max(0, limit - updated), math.max(0, pttl) }
        """;

    private const string DistinctWindowScript = """
        local limit = tonumber(ARGV[1])
        local current = redis.call('SCARD', KEYS[1])
        if current >= limit then
          return { 0, 0, math.max(1000, redis.call('PTTL', KEYS[1])) }
        end
        if ARGV[3] ~= '' then
          current = current + redis.call('SADD', KEYS[1], ARGV[3])
          if redis.call('PTTL', KEYS[1]) < 0 then redis.call('PEXPIRE', KEYS[1], ARGV[2]) end
        end
        return { 1, limit - current, 0 }
        """;

    private const string SlidingWindowScript = """
        local t = redis.call('TIME')
        local nowMs = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local limit = tonumber(ARGV[1])
        local windowMs = tonumber(ARGV[2])
        local segments = math.max(1, tonumber(ARGV[3]))
        local cost = tonumber(ARGV[4])
        local segMs = math.max(1, math.floor(windowMs / segments))
        local curBucket = math.floor(nowMs / segMs)
        local minBucket = curBucket - segments + 1
        local fields = redis.call('HGETALL', KEYS[1])
        local total = 0
        local oldestBucket = curBucket
        for i = 1, #fields, 2 do
          local b = tonumber(fields[i])
          local c = tonumber(fields[i + 1])
          if b < minBucket then
            redis.call('HDEL', KEYS[1], fields[i])
          else
            total = total + c
            if b < oldestBucket then oldestBucket = b end
          end
        end
        if total + cost > limit then
          local expireBucket = oldestBucket + segments
          local retryMs = math.max(1000, expireBucket * segMs - nowMs)
          return { 0, math.max(0, limit - total), retryMs }
        end
        redis.call('HINCRBY', KEYS[1], tostring(curBucket), cost)
        redis.call('PEXPIRE', KEYS[1], windowMs + segMs)
        return { 1, math.max(0, limit - total - cost), 0 }
        """;

    private const string TokenBucketScript = """
        local t = redis.call('TIME')
        local nowMs = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local burst = tonumber(ARGV[1])
        local tokensPerPeriod = tonumber(ARGV[2])
        local periodMs = math.max(1, tonumber(ARGV[3]))
        local cost = tonumber(ARGV[4])
        local data = redis.call('HMGET', KEYS[1], 'tokens', 'ts')
        local tokens = tonumber(data[1])
        local lastTs = tonumber(data[2])
        if tokens == nil or lastTs == nil then
          tokens = burst
          lastTs = nowMs
        else
          local elapsed = math.max(0, nowMs - lastTs)
          if elapsed > 0 and tokens < burst then
            local periods = math.floor(elapsed / periodMs)
            if periods > 0 then
              tokens = math.min(burst, tokens + periods * tokensPerPeriod)
              lastTs = lastTs + periods * periodMs
            end
          elseif tokens >= burst then
            lastTs = nowMs
          end
        end
        local ttlMs = math.max(periodMs * 2, math.ceil(burst / math.max(1, tokensPerPeriod)) * periodMs)
        if tokens < cost then
          local missing = cost - tokens
          local periodsNeeded = math.ceil(missing / math.max(1, tokensPerPeriod))
          local retryMs = math.max(1000, lastTs + periodsNeeded * periodMs - nowMs)
          redis.call('HSET', KEYS[1], 'tokens', tokens, 'ts', lastTs)
          redis.call('PEXPIRE', KEYS[1], ttlMs)
          return { 0, tokens, retryMs }
        end
        tokens = tokens - cost
        redis.call('HSET', KEYS[1], 'tokens', tokens, 'ts', lastTs)
        redis.call('PEXPIRE', KEYS[1], ttlMs)
        return { 1, tokens, 0 }
        """;

    /// <summary>
    /// A token bucket for one member of a group. Without a token, the member gets a ban, and the group gets one when enough of
    /// its members have a ban at the same time. The scores of the sorted set are the ends of these bans.
    /// </summary>
    private const string BudgetOrBanScript = $$"""
        local function take()
        {{TokenBucketScript}}
        end
        if take()[1] == 1 then return { 1, 0 } end
        local t = redis.call('TIME')
        local nowMs = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local banMs = tonumber(ARGV[5])
        redis.call('SET', KEYS[2], '1', 'PX', banMs)
        redis.call('ZREMRANGEBYSCORE', KEYS[3], '-inf', nowMs)
        redis.call('ZADD', KEYS[3], nowMs + banMs, ARGV[7])
        redis.call('PEXPIRE', KEYS[3], banMs)
        if redis.call('ZCARD', KEYS[3]) < tonumber(ARGV[6]) then return { 0, 0 } end
        redis.call('SET', KEYS[4], '1', 'PX', banMs)
        return { 0, 1 }
        """;

    private readonly IConnectionMultiplexer? _redis;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ValkeyRateLimitStore> _logger;
    private long _backoffUntilTicks;

    /// <summary>
    /// Creates a Valkey rate-limit store.
    /// </summary>
    /// <param name="timeProvider">Clock used for circuit-breaker backoff recovery.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="redis">Optional Valkey connection multiplexer; when absent, callers use local limiters.</param>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public ValkeyRateLimitStore(
        TimeProvider timeProvider,
        ILogger<ValkeyRateLimitStore> logger,
        IConnectionMultiplexer? redis = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _timeProvider = timeProvider;
        _logger = logger;
        _redis = redis;
    }

    /// <summary>
    /// Whether Valkey is configured, connected, and not inside a transient failure backoff window.
    /// </summary>
    public bool IsAvailable =>
        _redis is not null
        && _redis.IsConnected
        && Volatile.Read(ref _backoffUntilTicks) <= _timeProvider.GetUtcNow().UtcTicks;

    /// <summary>Attempts to acquire permits from a distributed fixed-window counter.</summary>
    public ValueTask<ValkeyRateLimitDecision?> TryAcquireFixedWindowAsync(
        string partitionKey,
        int permitLimit,
        TimeSpan window,
        int cost = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(partitionKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(permitLimit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);

        long windowMs = Math.Max(1, (long)Math.Ceiling(window.TotalMilliseconds));

        return EvaluateScriptAsync(
            FixedWindowScript,
            KeyPrefix + partitionKey,
            [permitLimit, windowMs, cost],
            cancellationToken);
    }

    /// <summary>
    /// Attempts to count a value in a distributed fixed window that counts each value once. Without a value, it only asks
    /// whether the window has room.
    /// </summary>
    public ValueTask<ValkeyRateLimitDecision?> TryAcquireDistinctAsync(
        string partitionKey,
        int permitLimit,
        TimeSpan window,
        string? value,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(partitionKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(permitLimit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        long windowMs = Math.Max(1, (long)Math.Ceiling(window.TotalMilliseconds));

        return EvaluateScriptAsync(
            DistinctWindowScript,
            KeyPrefix + partitionKey,
            [permitLimit, windowMs, value ?? string.Empty],
            cancellationToken);
    }

    /// <summary>Reads the current integer counter of a fixed-window key without consuming a permit.</summary>
    public async ValueTask<long?> GetCounterAsync(
        string partitionKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(partitionKey);

        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (!IsAvailable)
        {
            return null;
        }

        try
        {
            IDatabase db = _redis!.GetDatabase();
            RedisValue value = await db.StringGetAsync(KeyPrefix + partitionKey).WaitAsync(LongestWait, CancellationToken.None).ConfigureAwait(false);

            if (value.IsNullOrEmpty)
            {
                return 0L;
            }

            return long.TryParse((string?)value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long count)
                ? count
                : 0L;
        }
        catch (Exception ex)
        {
            TripBackoff(ex);
            return null;
        }
    }

    /// <summary>Attempts to acquire permits from a distributed segmented sliding window.</summary>
    public ValueTask<ValkeyRateLimitDecision?> TryAcquireSlidingWindowAsync(
        string partitionKey,
        int permitLimit,
        TimeSpan window,
        int segments,
        int cost = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(partitionKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(permitLimit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(segments);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);

        long windowMs = Math.Max(1, (long)Math.Ceiling(window.TotalMilliseconds));

        return EvaluateScriptAsync(
            SlidingWindowScript,
            KeyPrefix + partitionKey,
            [permitLimit, windowMs, segments, cost],
            cancellationToken);
    }

    /// <summary>Attempts to acquire permits from a distributed token bucket.</summary>
    public ValueTask<ValkeyRateLimitDecision?> TryAcquireTokenBucketAsync(
        string partitionKey,
        int burst,
        int tokensPerPeriod,
        TimeSpan period,
        int cost = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(partitionKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(burst);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tokensPerPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);

        long periodMs = Math.Max(1, (long)Math.Ceiling(period.TotalMilliseconds));

        return EvaluateScriptAsync(
            TokenBucketScript,
            KeyPrefix + partitionKey,
            [burst, tokensPerPeriod, periodMs, cost],
            cancellationToken);
    }

    /// <summary>Asks in one command whether a member of a group, or the whole group, has a ban.</summary>
    /// <param name="group">
    /// The group. The name needs a part in braces, so that a cluster keeps all keys of the group on one server.
    /// </param>
    /// <param name="member">The member.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer, or <see langword="null"/> when Valkey gives none.</returns>
    public async ValueTask<bool?> IsBannedAsync(
        string group,
        string member,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(group);
        ArgumentException.ThrowIfNullOrEmpty(member);

        if (cancellationToken.IsCancellationRequested || !IsAvailable)
        {
            return null;
        }

        try
        {
            IDatabase db = _redis!.GetDatabase();
            RedisValue[] bans = await db.StringGetAsync([BanKeyPrefix + group, $"{BanKeyPrefix}{group}:{member}"])
                .WaitAsync(LongestWait, CancellationToken.None).ConfigureAwait(false);

            return !bans[0].IsNull || !bans[1].IsNull;
        }
        catch (Exception ex)
        {
            TripBackoff(ex);
            return null;
        }
    }

    /// <summary>
    /// Takes one token of a member of a group. Without a token, the same step gives the member a ban, and the whole group too
    /// when <paramref name="membersForGroupBan"/> of its members have one at the same time.
    /// </summary>
    /// <param name="group">The group, with a part in braces as in <see cref="IsBannedAsync"/>.</param>
    /// <param name="member">The member.</param>
    /// <param name="burst">Tokens of a full bucket.</param>
    /// <param name="tokensPerPeriod">New tokens after each period.</param>
    /// <param name="period">The period.</param>
    /// <param name="ban">How long a ban lasts.</param>
    /// <param name="membersForGroupBan">Members with a ban that give the group one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision, or <see langword="null"/> when Valkey gives none.</returns>
    public async ValueTask<ValkeyBudgetDecision?> TryAcquireOrBanAsync(
        string group,
        string member,
        int burst,
        int tokensPerPeriod,
        TimeSpan period,
        TimeSpan ban,
        int membersForGroupBan,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(group);
        ArgumentException.ThrowIfNullOrEmpty(member);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(burst);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tokensPerPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ban, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(membersForGroupBan);

        if (cancellationToken.IsCancellationRequested || !IsAvailable)
        {
            return null;
        }

        try
        {
            IDatabase db = _redis!.GetDatabase();
            RedisResult raw = await db.ScriptEvaluateAsync(
                    BudgetOrBanScript,
                    [
                        $"{KeyPrefix}{group}:{member}",
                        $"{BanKeyPrefix}{group}:{member}",
                        KeyPrefix + group,
                        BanKeyPrefix + group,
                    ],
                    [
                        burst,
                        tokensPerPeriod,
                        Math.Max(1, (long)Math.Ceiling(period.TotalMilliseconds)),
                        1,
                        Math.Max(1, (long)Math.Ceiling(ban.TotalMilliseconds)),
                        membersForGroupBan,
                        member,
                    ])
                .WaitAsync(LongestWait, CancellationToken.None).ConfigureAwait(false);

            return (RedisResult[]?)raw is { Length: 2 } parts
                ? new ValkeyBudgetDecision((long)parts[0] == 1, (long)parts[1] == 1)
                : null;
        }
        catch (Exception ex)
        {
            TripBackoff(ex);
            return null;
        }
    }

    private async ValueTask<ValkeyRateLimitDecision?> EvaluateScriptAsync(
        string script,
        string fullKey,
        RedisValue[] arguments,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !IsAvailable)
        {
            return null;
        }

        try
        {
            IDatabase db = _redis!.GetDatabase();
            RedisResult raw = await db.ScriptEvaluateAsync(script, [fullKey], arguments).WaitAsync(LongestWait, CancellationToken.None).ConfigureAwait(false);
            return ParseDecision(raw);
        }
        catch (Exception ex)
        {
            TripBackoff(ex);
            return null;
        }
    }

    internal static ValkeyRateLimitDecision? ParseDecision(RedisResult raw)
    {
        if (raw.IsNull)
        {
            return null;
        }

        RedisResult[]? parts = (RedisResult[]?)raw;
        if (parts is not { Length: >= 3 })
        {
            return null;
        }

        bool allowed = (long)parts[0] != 0L;
        long remaining = Math.Max(0L, (long)parts[1]);
        long retryMs = Math.Max(0L, (long)parts[2]);

        TimeSpan? retryAfter = allowed
            ? null
            : retryMs > 0
                ? TimeSpan.FromMilliseconds(retryMs)
                : TimeSpan.FromSeconds(1);

        return new ValkeyRateLimitDecision(allowed, remaining, retryAfter);
    }

    /// <summary>Uses the local limiters for some seconds.</summary>
    /// <remarks>
    /// Every exception comes here. When the client gives up a connection that does not answer, its commands end with
    /// an <see cref="InvalidOperationException"/> or a <see cref="TaskCanceledException"/>, and no failure of Valkey
    /// may become the failure of a request.
    /// </remarks>
    private void TripBackoff(Exception ex)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        long before = Interlocked.Exchange(ref _backoffUntilTicks, now.Add(FailureBackoff).UtcTicks);

        // When Valkey hangs, all requests of half a second fail together, and a visit asks two questions. One line is
        // enough for them.
        if (before <= now.UtcTicks)
        {
            ValkeyFallbackActive(_logger, ex);
        }
    }

    [LoggerMessage(
        EventId = 5401,
        Level = LogLevel.Warning,
        Message = "Valkey rate-limit store failed; falling back to local in-memory rate limiting for 5 seconds.")]
    private static partial void ValkeyFallbackActive(ILogger logger, Exception ex);
}
