using System.Collections.Concurrent;

using Kyberware.Edge.Telemetry;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Edge.RateLimiting;

/// <summary>
/// The anti-enumeration budget: a token bucket over resolve requests that ended in 404, and
/// a shadow ban for the address that drains it.
/// </summary>
/// <remarks>
/// <para>
/// This is the single most important of the edge rate limits, and the reason it lives here rather than in
/// the rate limiting middleware is that it is a limit on a <em>response</em>. Middleware decides
/// before the handler runs and therefore cannot know whether a request will find a link; only the
/// resolve pipeline can, which is why it calls <see cref="RegisterAsync"/> at the point it has decided to
/// answer 404.
/// </para>
/// <para>
/// It is a separate partition from the sliding window over successful resolves, and that separation
/// is the whole point. Sharing a counter would mean a campaign going viral — a burst of
/// <em>successes</em> — exhausts the budget and switches the enumeration defence off at the moment
/// the service is most visible and most worth scanning.
/// </para>
/// <para>
/// The ban is a shadow ban rather than a block. A banned client keeps receiving the same 404 body as
/// any other miss, produced without a cache lookup or a database query, so the scan looks exactly as
/// it did before while costing the service nothing. Answering 429 instead would tell the scanner it
/// had been detected and would hand it a reliable oracle for "this address range is being watched".
/// </para>
/// <para>
/// The people of an office, of a mobile network or of a VPN share a network, and they must not lose their short links
/// because of one of them. So the budget and the ban belong to one <see cref="NotFoundSource"/>. The whole network gets a
/// ban only when <see cref="AddressesForNetworkBan"/> of its addresses have one at the same time.
/// </para>
/// </remarks>
public sealed partial class NotFoundEnumerationGuard
{
    /// <summary>How many addresses of a network must have a ban before the whole network gets one.</summary>
    /// <remarks>
    /// With IPv4, one person has one or two addresses, for example a line at home and a telephone, so five of them are not one
    /// person. With the default limits, a scanner that changes its address after each ban gets 5 × 40 slugs from its network. One
    /// address that never drains its budget can ask for 340 slugs in the same 15 minutes, so to change the address after a ban
    /// gives no advantage. This is true for up to eight addresses. With IPv6, one line can have 256 ranges of the size
    /// <c>/64</c>, so one person can still get the ban for a <c>/48</c>. A number above 256 would give a scanner with such a line
    /// more than 10,000 slugs.
    /// </remarks>
    internal const int AddressesForNetworkBan = 5;

    private readonly Lock _gate = new();
    private readonly Dictionary<NotFoundSource, Bucket> _budgets = [];
    private readonly Dictionary<NotFoundSource, List<BannedAddress>> _bannedAddresses = [];
    private readonly ConcurrentDictionary<NotFoundSource, long> _bans = new();
    private readonly TimeProvider _timeProvider;
    private readonly EdgeMetrics _metrics;
    private readonly ILogger<NotFoundEnumerationGuard> _logger;
    private readonly ValkeyRateLimitStore? _distributedStore;
    private readonly int _capacity;
    private readonly int _tokensPerPeriod;
    private readonly int _burst;
    private readonly TimeSpan _period;
    private long _nextSweep;

    /// <summary>Creates the guard.</summary>
    /// <param name="options">Edge rate limit options; supplies the budget values.</param>
    /// <param name="timeProvider">Clock driving the budgets and the end of a ban.</param>
    /// <param name="metrics">Edge instruments; counts requests answered from the ban list.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="distributedStore">Optional Valkey store for sharing 404 budgets and shadow bans across replicas.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public NotFoundEnumerationGuard(
        IOptions<EdgeRateLimitOptions> options,
        TimeProvider timeProvider,
        EdgeMetrics metrics,
        ILogger<NotFoundEnumerationGuard> logger,
        ValkeyRateLimitStore? distributedStore = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logger);

        NotFoundRateLimitOptions notFound = options.Value.NotFound;

        _timeProvider = timeProvider;
        _metrics = metrics;
        _logger = logger;
        _distributedStore = distributedStore;
        _capacity = notFound.TrackedPrefixCapacity;
        ShadowBanWindow = TimeSpan.FromMinutes(notFound.ShadowBanMinutes);

        _tokensPerPeriod = notFound.TokensPerPeriod;
        _burst = Math.Max(notFound.Burst, _tokensPerPeriod);
        _period = TimeSpan.FromSeconds(notFound.ReplenishmentPeriodSeconds);
    }

    /// <summary>How many budgets, bans and counted networks this replica keeps, for diagnostics.</summary>
    internal int Tracked
    {
        get
        {
            lock (_gate)
            {
                return _budgets.Count + _bannedAddresses.Count + _bans.Count;
            }
        }
    }

    /// <summary>How many budgets this replica counts itself, for diagnostics.</summary>
    internal int TrackedBudgets
    {
        get
        {
            lock (_gate)
            {
                return _budgets.Count;
            }
        }
    }

    /// <summary>How long an address or a network stays shadow banned.</summary>
    public TimeSpan ShadowBanWindow { get; }

    /// <summary>
    /// Whether this replica knows a shadow ban for the address or for its network, so that the request must be answered
    /// without touching the cache or the database.
    /// </summary>
    /// <param name="source">Who asks, and for which host.</param>
    /// <returns><see langword="true"/> when the source is banned.</returns>
    public bool IsShadowBanned(NotFoundSource source)
    {
        ForgetEnded();

        if (string.IsNullOrEmpty(source.Address) || !(HasLocalBan(source) || HasLocalBan(source.WholeNetwork)))
        {
            return false;
        }

        _metrics.RecordShadowBanned();
        return true;
    }

    /// <summary>
    /// Asks Valkey for the bans of a request, and does not wait for the answer. <see cref="IsShadowBannedAsync"/> of the
    /// same request takes it.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="network">The client's network prefix.</param>
    /// <remarks>
    /// The rate limit asks Valkey for each redirect too. The client sends both questions together, so a visitor waits for
    /// one round trip and not for two.
    /// </remarks>
    internal void StartLookup(HttpContext context, string network)
    {
        if (_distributedStore is { IsAvailable: true } valkey
            && NotFoundSource.TryRead(context, network, out NotFoundSource source)
            && !_bans.ContainsKey(source)
            && !_bans.ContainsKey(source.WholeNetwork))
        {
            context.Features.Set(new StartedLookup(
                source,
                valkey.IsBannedAsync(ValkeyName(source.WholeNetwork), source.Address, context.RequestAborted).AsTask()));
        }
    }

    /// <summary>Reads the source of a request, or takes it from the lookup that <see cref="StartLookup"/> started.</summary>
    /// <param name="context">The request.</param>
    /// <param name="network">The client's network prefix.</param>
    /// <param name="source">The source.</param>
    /// <returns><see langword="false"/> when the request names no usable host.</returns>
    internal static bool TryReadSource(HttpContext context, string network, out NotFoundSource source)
    {
        if (context.Features.Get<StartedLookup>() is { } started)
        {
            source = started.Source;
            return true;
        }

        return NotFoundSource.TryRead(context, network, out source);
    }

    /// <summary>
    /// Whether the address or its network is shadow banned, on this replica or on another one.
    /// </summary>
    /// <param name="context">The request, which can have a lookup that <see cref="StartLookup"/> started.</param>
    /// <param name="source">Who asks, and for which host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the source is banned on this instance or cluster-wide.</returns>
    public async ValueTask<bool> IsShadowBannedAsync(HttpContext context, NotFoundSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrEmpty(source.Address))
        {
            return false;
        }

        if (IsShadowBanned(source))
        {
            return true;
        }

        // Without the middleware (Enabled = false), nothing started a lookup.
        Task<bool?>? lookup = context.Features.Get<StartedLookup>() is { } started && started.Source == source
            ? started.Answer
            : _distributedStore is { IsAvailable: true } valkey
                ? valkey.IsBannedAsync(ValkeyName(source.WholeNetwork), source.Address, cancellationToken).AsTask()
                : null;

        if (lookup is null || await lookup != true)
        {
            return false;
        }

        // This node does not keep the ban, because only Valkey knows when it ends. Each request asks Valkey anyway.
        _metrics.RecordShadowBanned();

        return true;
    }

    /// <summary>
    /// Charges one 404 to its source across replicas when Valkey is available and falls back
    /// to the local token bucket when Valkey is absent or degraded.
    /// </summary>
    /// <param name="source">Who asked, and for which host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The budget verdict.</returns>
    public async ValueTask<NotFoundVerdict> RegisterAsync(NotFoundSource source, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(source.Address))
        {
            return NotFoundVerdict.WithinBudget;
        }

        if (_distributedStore is { IsAvailable: true } valkey)
        {
            ValkeyBudgetDecision? decision = await valkey.TryAcquireOrBanAsync(
                ValkeyName(source.WholeNetwork),
                source.Address,
                _burst,
                _tokensPerPeriod,
                _period,
                ShadowBanWindow,
                AddressesForNetworkBan,
                cancellationToken).ConfigureAwait(false);

            if (decision is { } result)
            {
                if (result.IsAcquired)
                {
                    return NotFoundVerdict.WithinBudget;
                }

                lock (_gate)
                {
                    Ban(source, result.IsGroupBanned);
                }

                return NotFoundVerdict.Exhausted;
            }
        }

        return Register(source);
    }

    /// <summary>
    /// Charges one 404 to its source on this replica alone, with the rules that the script of
    /// <see cref="ValkeyRateLimitStore.TryAcquireOrBanAsync"/> has.
    /// </summary>
    /// <param name="source">Who asked, and for which host.</param>
    /// <returns>
    /// <see cref="NotFoundVerdict.WithinBudget"/> while the source has tokens, and
    /// <see cref="NotFoundVerdict.Exhausted"/> for the request that drains the bucket — which also
    /// arms the shadow ban.
    /// </returns>
    public NotFoundVerdict Register(NotFoundSource source)
    {
        if (string.IsNullOrEmpty(source.Address))
        {
            return NotFoundVerdict.WithinBudget;
        }

        lock (_gate)
        {
            if (TryTakeToken(source))
            {
                return NotFoundVerdict.WithinBudget;
            }

            Ban(source, isNetworkBanned: CountBan(source));
        }

        return NotFoundVerdict.Exhausted;
    }

    /// <summary>
    /// The name of a network in Valkey, for one host and one kind of request. The braces keep all keys of the name on one
    /// server of a cluster, where the script and the question about the bans need them.
    /// </summary>
    private static string ValkeyName(NotFoundSource network) =>
        $"404:{{{network.Network}|{network.Host}}}:{(network.IsNavigation ? "page" : "part")}";

    private bool HasLocalBan(NotFoundSource source)
    {
        if (!_bans.TryGetValue(source, out long expiresAt))
        {
            return false;
        }

        if (_timeProvider.GetUtcNow().UtcTicks < expiresAt)
        {
            return true;
        }

        _ = _bans.TryRemove(new KeyValuePair<NotFoundSource, long>(source, expiresAt));
        return false;
    }

    /// <summary>Drops what has ended, once in the time of a ban.</summary>
    /// <remarks>
    /// The entries have the address of a visitor, and README.md says how long a rate limit keeps one. A visitor who does not
    /// come back would otherwise stay here until the process ends. Each visit asks for this, so it must cost almost nothing.
    /// </remarks>
    private void ForgetEnded()
    {
        long now = _timeProvider.GetUtcNow().UtcTicks;
        long due = Volatile.Read(ref _nextSweep);

        if (now < due || Interlocked.CompareExchange(ref _nextSweep, now + ShadowBanWindow.Ticks, due) != due)
        {
            return;
        }

        lock (_gate)
        {
            DropFullBudgets(now);
            DropEndedAddresses(now);
            DropEndedBans(now);
        }
    }

    /// <summary>Drops the buckets that are full again, because such a bucket says the same as no bucket.</summary>
    private void DropFullBudgets(long now)
    {
        foreach ((NotFoundSource source, Bucket stored) in _budgets)
        {
            if (Refill(stored, now).Tokens >= _burst)
            {
                _ = _budgets.Remove(source);
            }
        }
    }

    /// <summary>Drops the networks whose addresses have no ban anymore.</summary>
    private void DropEndedAddresses(long now)
    {
        foreach ((NotFoundSource network, List<BannedAddress> stored) in _bannedAddresses)
        {
            _ = stored.RemoveAll(address => address.Until <= now);

            if (stored.Count == 0)
            {
                _ = _bannedAddresses.Remove(network);
            }
        }
    }

    private void DropEndedBans(long now)
    {
        foreach (KeyValuePair<NotFoundSource, long> entry in _bans)
        {
            if (entry.Value <= now)
            {
                _ = _bans.TryRemove(entry);
            }
        }
    }

    /// <summary>Takes one token. The caller holds the lock.</summary>
    /// <remarks>
    /// The visitors choose the keys, so the number of buckets has a limit. When most of them are in use, every source starts
    /// again: a scanner needs far more requests to get there than a new budget gives.
    /// </remarks>
    private bool TryTakeToken(NotFoundSource source)
    {
        long now = _timeProvider.GetUtcNow().UtcTicks;
        bool isKnown = _budgets.TryGetValue(source, out Bucket known);
        Bucket bucket = isKnown ? Refill(known, now) : new Bucket(_burst, now);

        if (!isKnown && _budgets.Count >= _capacity)
        {
            DropFullBudgets(now);

            if (_budgets.Count > _capacity / 2)
            {
                _budgets.Clear();
            }
        }

        bool hasToken = bucket.Tokens > 0;
        _budgets[source] = hasToken ? bucket with { Tokens = bucket.Tokens - 1 } : bucket;

        return hasToken;
    }

    private Bucket Refill(Bucket bucket, long now)
    {
        long periods = Math.Max(0, now - bucket.Since) / _period.Ticks;
        long tokens = Math.Min(_burst, bucket.Tokens + (periods * _tokensPerPeriod));

        return new Bucket((int)tokens, tokens >= _burst ? now : bucket.Since + (periods * _period.Ticks));
    }

    /// <summary>
    /// Notes the ban of an address and says whether its network has enough of them. The caller holds the lock.
    /// </summary>
    private bool CountBan(NotFoundSource source)
    {
        NotFoundSource network = source.WholeNetwork;
        long now = _timeProvider.GetUtcNow().UtcTicks;

        if (!_bannedAddresses.TryGetValue(network, out List<BannedAddress>? addresses))
        {
            if (_bannedAddresses.Count >= _capacity)
            {
                DropEndedAddresses(now);

                if (_bannedAddresses.Count > _capacity / 2)
                {
                    _bannedAddresses.Clear();
                }
            }

            _bannedAddresses[network] = addresses = [];
        }

        _ = addresses.RemoveAll(address => address.Until <= now || address.Address == source.Address);
        addresses.Add(new BannedAddress(source.Address, now + ShadowBanWindow.Ticks));

        if (addresses.Count < AddressesForNetworkBan)
        {
            return false;
        }

        _ = _bannedAddresses.Remove(network);
        return true;
    }

    /// <summary>Puts a source on the ban list, and its network when that has a ban too, keeping the list bounded.</summary>
    /// <remarks>
    /// The list is capacity bounded because its key space is chosen by the attacker: a scan from a
    /// large IPv6 allocation walks through many prefixes, and an unbounded dictionary would make the
    /// defence into the memory exhaustion primitive it was installed to prevent. Over capacity, expired
    /// entries are dropped first and only the earliest-expiring excess entries are evicted so active
    /// bans stay intact.
    /// </remarks>
    private void Ban(NotFoundSource source, bool isNetworkBanned)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (_bans.Count >= _capacity)
        {
            Prune(now.UtcTicks);
        }

        long expiresAt = now.Add(ShadowBanWindow).UtcTicks;
        int minutes = (int)ShadowBanWindow.TotalMinutes;

        if (!_bans.ContainsKey(source))
        {
            EdgeLog.ShadowBanned(_logger, source.Network, source.Host, minutes);
        }

        _bans[source] = expiresAt;

        if (!isNetworkBanned)
        {
            return;
        }

        if (!_bans.ContainsKey(source.WholeNetwork))
        {
            EdgeLog.NetworkShadowBanned(_logger, source.Network, source.Host, minutes);
        }

        _bans[source.WholeNetwork] = expiresAt;
    }

    private void Prune(long now)
    {
        DropEndedBans(now);

        if (_bans.Count >= _capacity)
        {
            int overflow = _bans.Count - _capacity + 1;
            int evicted = 0;

            foreach (KeyValuePair<NotFoundSource, long> candidate in _bans.OrderBy(static entry => entry.Value))
            {
                if (evicted >= overflow)
                {
                    break;
                }

                if (_bans.TryRemove(candidate))
                {
                    evicted++;
                }
            }

            if (evicted > 0)
            {
                BanListOverflowed(_logger, _bans.Count);
            }
        }
    }

    /// <summary>The tokens of one source, and since when it waits for the next ones.</summary>
    private readonly record struct Bucket(int Tokens, long Since);

    /// <summary>An address with a ban, and when the ban ends.</summary>
    private readonly record struct BannedAddress(string Address, long Until);

    /// <summary>The ban lookup of a request that is on its way to Valkey or back.</summary>
    private sealed record StartedLookup(NotFoundSource Source, Task<bool?> Answer);

    [LoggerMessage(
        EventId = 1006,
        Level = LogLevel.Warning,
        Message = "The enumeration shadow ban list reached capacity ({Count} active bans retained) and evicted oldest entries; a distributed scan is in progress.")]
    private static partial void BanListOverflowed(ILogger logger, int count);
}

/// <summary>Outcome of charging one 404 to its source.</summary>
public enum NotFoundVerdict
{
    /// <summary>The source still has tokens; answer the 404 normally.</summary>
    WithinBudget = 0,

    /// <summary>The source drained its bucket; it is now shadow banned and gets 429 once.</summary>
    Exhausted = 1,
}
