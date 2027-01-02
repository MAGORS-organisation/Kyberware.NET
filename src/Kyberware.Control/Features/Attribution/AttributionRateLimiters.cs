using System.Net;
using System.Threading.RateLimiting;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// The rate limits of the SDK endpoints, keyed by installation and by caller address.
/// </summary>
/// <remarks>
/// <para>
/// These are endpoint-level limiters rather than <c>Microsoft.AspNetCore.RateLimiting</c> policies
/// for one concrete reason: both SDK limits are keyed on <c>install_id</c>, and <c>install_id</c>
/// arrives in the JSON body. The rate limiting middleware runs long before the body is read, so a
/// middleware policy would have to buffer and parse every request just to find its partition key —
/// which is exactly the work the limit exists to avoid. Acquiring the lease after the body is
/// deserialized costs one parse of a bounded payload and gets the correct partition.
/// </para>
/// <para>
/// Resolve is a fixed window of five per hour per installation,
/// because an SDK keeps the answer and asks again only with new evidence, and five leaves room for
/// retries. Events is a token bucket of sixty a minute with a burst of a hundred and twenty,
/// which lets an application that was offline flush its queue in one go and then settle. Wrong
/// claim codes are limited per tenant and network prefix rather than per installation, because
/// <c>install_id</c> is chosen by the caller and a guesser simply sends a new one each time.
/// </para>
/// <para>
/// For the same reason resolve, resolve-link and events also have a per-network limit, keyed on the
/// tenant and the caller's <c>/24</c> or <c>/48</c>. The per-installation limits bound a correct SDK;
/// the network limits bound a client that rotates <c>install_id</c> to write installations and events
/// without end, or to test slugs. They are generous, because carrier-grade NAT puts many real devices
/// behind one prefix. All callers of a tenant without a public address share one key (<see cref="KeyOf"/>).
/// </para>
/// <para>
/// Every limit of a caller has <c>QueueLimit = 0</c>. A queued SDK request is a request the device is waiting
/// on; refusing immediately with <c>Retry-After</c> is both cheaper and more honest than holding the
/// connection open.
/// </para>
/// <para>
/// A body of more than <see cref="LargeBodyBytes"/> also needs one of <see cref="LargeBodies"/> places, because it needs much
/// memory of this replica. A network gets only some of them. A complete body waits for its turn: the work for one needs less
/// than a second.
/// </para>
/// </remarks>
public sealed partial class AttributionRateLimiters : IDisposable
{
    /// <summary>The largest body that needs no place, in bytes. A batch is normally much smaller.</summary>
    internal const int LargeBodyBytes = 128 * 1024;

    /// <summary>How many larger bodies this replica receives at the same time.</summary>
    internal const int LargeBodies = 32;

    /// <summary>How many of them one network can send. Each person who has the app can send bodies that never end.</summary>
    internal const int LargeBodiesOfANetwork = 4;

    /// <summary>How many of them all callers of a tenant without a public address can send together.</summary>
    internal const int LargeBodiesWithoutAPublicAddress = 16;

    /// <summary>
    /// How many of them it handles at the same time. The events of a body of 1 MiB can need 30 MiB of memory, and each person who
    /// has an SDK key can send many of them at once.
    /// </summary>
    internal const int LargeBodiesAtWork = 4;

    /// <summary>
    /// How many times the limits of one network the callers of a tenant without a public address share, for the three network
    /// limits and for the unknown slugs. Their address does not tell them apart, so this key can hold all users of an app. With
    /// the limits of one network, one of them could close the routes for all others with some requests.
    /// </summary>
    internal const int NetworksWithoutAPublicAddress = 20;

    /// <summary>How long a larger body can need until it is complete. By default, no SDK waits longer than 20 seconds for an answer.</summary>
    internal static readonly TimeSpan LongestArrival = TimeSpan.FromMinutes(1);

    /// <summary>The bytes of an event in a full batch of 1 MiB.</summary>
    private const int BytesOfAnEvent = 1024 * 1024 / EventBatchDto.MaxEventsPerBatch;

    private const string ClaimCodeFailurePrefix = "attr:ccf:";
    private const string UnknownSlugPrefix = "attr:lrmiss:";
    private const string WithoutAPublicAddress = "|private";

    private readonly PartitionedRateLimiter<string> _resolve;
    private readonly PartitionedRateLimiter<string> _events;
    private readonly PartitionedRateLimiter<string> _claimCodeFailures;
    private readonly int _claimCodeFailurePermitLimit;
    private readonly TimeSpan _claimCodeFailureWindow;
    private readonly PartitionedRateLimiter<string> _claimCodeIssue;
    private readonly PartitionedRateLimiter<string> _linkResolve;
    private readonly PartitionedRateLimiter<string> _linkResolveAnonymous;
    private readonly PartitionedRateLimiter<string> _loginHint;
    private readonly PartitionedRateLimiter<string> _resolveNetwork;
    private readonly PartitionedRateLimiter<string> _eventsNetwork;
    private readonly PartitionedRateLimiter<string> _linkResolveNetwork;
    private readonly int _unknownSlugLimit;
    private readonly MemoryCache _unknownSlugs = new(new MemoryCacheOptions());
    private readonly ConcurrencyLimiter _largeBodies = new(new ConcurrencyLimiterOptions { PermitLimit = LargeBodies });
    private readonly PartitionedRateLimiter<string> _largeBodiesOfANetwork = PartitionedRateLimiter.Create<string, string>(
        static key => RateLimitPartition.GetConcurrencyLimiter(
            key,
            static network => new ConcurrencyLimiterOptions
            {
                PermitLimit = HasNoPublicAddress(network) ? LargeBodiesWithoutAPublicAddress : LargeBodiesOfANetwork,
            }));
    private readonly ConcurrencyLimiter _largeBodiesAtWork = new(
        new ConcurrencyLimiterOptions { PermitLimit = LargeBodiesAtWork, QueueLimit = LargeBodies });
    private readonly int _eventsNetworkLimit;
    private readonly ValkeyRateLimitStore? _distributedStore;
    private readonly ILogger<AttributionRateLimiters>? _logger;
    private int _hasWarned;
    private bool _disposed;

    /// <summary>
    /// Creates the limiters.
    /// </summary>
    /// <param name="options">The configured limits.</param>
    /// <param name="distributedStore">Optional Valkey store for sharing attribution limits across replicas.</param>
    /// <param name="logger">Gets the warning about a proxy that is not configured.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public AttributionRateLimiters(
        IOptions<AttributionRateLimitOptions> options,
        ValkeyRateLimitStore? distributedStore = null,
        ILogger<AttributionRateLimiters>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        AttributionRateLimitOptions limits = options.Value;
        _distributedStore = distributedStore;
        _logger = logger;
        _claimCodeFailurePermitLimit = limits.ClaimCodeFailurePermitLimit;

        TimeSpan resolveWindow = TimeSpan.FromMinutes(limits.ResolveWindowMinutes);
        _resolve = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(
                key,
                partition => ValkeyBackedRateLimiter.FixedWindow(
                    "attr:resolve:" + partition,
                    limits.ResolvePermitLimit,
                    resolveWindow,
                    distributedStore)));

        TimeSpan eventsPeriod = TimeSpan.FromSeconds(limits.EventsPeriodSeconds);
        _events = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(
                key,
                partition => ValkeyBackedRateLimiter.TokenBucket(
                    "attr:events:" + partition,
                    limits.EventsBurstLimit,
                    limits.EventsTokensPerPeriod,
                    eventsPeriod,
                    distributedStore)));

        _claimCodeFailureWindow = TimeSpan.FromSeconds(limits.ClaimCodeFailureWindowSeconds);
        _claimCodeFailures = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(
                key,
                partition => ValkeyBackedRateLimiter.FixedWindow(
                    ClaimCodeFailurePrefix + partition,
                    limits.ClaimCodeFailurePermitLimit,
                    _claimCodeFailureWindow,
                    distributedStore)));

        TimeSpan claimCodeIssueWindow = TimeSpan.FromSeconds(limits.ClaimCodeIssueWindowSeconds);
        _claimCodeIssue = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(
                key,
                partition => ValkeyBackedRateLimiter.FixedWindow(
                    "attr:cci:" + partition,
                    limits.ClaimCodeIssuePermitLimit,
                    claimCodeIssueWindow,
                    distributedStore)));

        TimeSpan linkResolvePeriod = TimeSpan.FromSeconds(limits.LinkResolvePeriodSeconds);
        _linkResolve = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(
                key,
                partition => ValkeyBackedRateLimiter.TokenBucket(
                    "attr:lr:" + partition,
                    limits.LinkResolveBurstLimit,
                    limits.LinkResolveTokensPerPeriod,
                    linkResolvePeriod,
                    distributedStore)));

        _linkResolveAnonymous = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(
                key,
                partition => ValkeyBackedRateLimiter.FixedWindow(
                    "attr:lra:" + partition,
                    limits.LinkResolveAnonymousPerMinute,
                    TimeSpan.FromMinutes(1),
                    distributedStore)));

        TimeSpan loginHintWindow = TimeSpan.FromSeconds(limits.LoginHintWindowSeconds);
        _loginHint = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(
                key,
                partition => ValkeyBackedRateLimiter.FixedWindow(
                    "attr:lhint:" + partition,
                    limits.LoginHintPermitLimit,
                    loginHintWindow,
                    distributedStore)));

        _resolveNetwork = PerNetworkPerMinute("attr:rnet:", limits.ResolvePerNetworkPerMinute, distributedStore);

        _eventsNetworkLimit = limits.EventsPerNetworkPerMinute;
        _eventsNetwork = PerNetworkPerMinute("attr:enet:", limits.EventsPerNetworkPerMinute, distributedStore);

        _linkResolveNetwork = PerNetworkPerMinute("attr:lrnet:", limits.LinkResolvePerNetworkPerMinute, distributedStore);
        _unknownSlugLimit = limits.LinkResolvePerNetworkPerMinute <= 0
            ? 0
            : Math.Max(1, limits.LinkResolvePerNetworkPerMinute / AttributionRateLimitOptions.LinkResolvesPerUnknownSlug);
    }

    /// <summary>The partition key of each limit for a caller network: the tenant and the network of the caller.</summary>
    /// <param name="tenantId">The tenant of the SDK key.</param>
    /// <param name="address">The address the request arrived from, after forwarded headers were applied.</param>
    /// <returns>
    /// The tenant with the <c>/24</c> or <c>/48</c> of a public address, with <c>private</c>, or with <c>unknown</c> for a request
    /// without an address.
    /// </returns>
    /// <remarks>
    /// An address that is not public belongs to an internal hop, typically a proxy whose forwarded headers the control plane does
    /// not trust. It says nothing about the client, so all these clients of a tenant share one key
    /// (<see cref="NetworksWithoutAPublicAddress"/>).
    /// </remarks>
    public string KeyOf(Guid tenantId, IPAddress? address)
    {
        IPAddress? canonical = IpAddressNormalization.Canonicalize(address);
        string tenant = tenantId.ToString("N");

        if (canonical is null || !TargetUrlPolicy.IsForbiddenAddress(canonical))
        {
            return string.Concat(tenant, "|", KyberwareKeyCredentialReader.AddressPrefix(canonical) ?? "unknown");
        }

        if (_logger is not null && Interlocked.Exchange(ref _hasWarned, 1) == 0)
        {
            LogNoPublicAddress(_logger, NetworksWithoutAPublicAddress);
        }

        return tenant + WithoutAPublicAddress;
    }

    /// <summary>How many times the limits of one network a key has.</summary>
    /// <param name="callerKey">The result of <see cref="KeyOf"/>.</param>
    /// <returns>1 for a network, and <see cref="NetworksWithoutAPublicAddress"/> for the callers without a public address.</returns>
    internal static int NetworksOf(string callerKey) =>
        HasNoPublicAddress(callerKey) ? NetworksWithoutAPublicAddress : 1;

    private static bool HasNoPublicAddress(string callerKey) =>
        callerKey.EndsWith(WithoutAPublicAddress, StringComparison.Ordinal);

    /// <summary>Takes a place for a body of more than <see cref="LargeBodyBytes"/>, before its rest arrives.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <returns>The leases, one after the other. The request keeps them until its end, and takes no more after a refusal.</returns>
    public IEnumerable<RateLimitLease> AcquireLargeBody(string callerKey)
    {
        yield return _largeBodiesOfANetwork.AttemptAcquire(callerKey);
        yield return _largeBodies.AttemptAcquire();
    }

    /// <summary>Waits until this replica can handle a large body that is complete.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease. The request keeps it until its end.</returns>
    public ValueTask<RateLimitLease> WaitForLargeBodyAsync(CancellationToken cancellationToken) =>
        _largeBodiesAtWork.AcquireAsync(1, cancellationToken);

    /// <summary>Takes one permit from the resolve limit of a caller network.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    public ValueTask<RateLimitLease> AcquireResolveFromNetworkAsync(string callerKey, CancellationToken cancellationToken) =>
        _resolveNetwork.AcquireAsync(callerKey, 1, cancellationToken);

    /// <summary>
    /// How many events of the limit of its network a batch costs: at least one for each 10 KiB. If only the events counted, one
    /// event of 1 MiB would cost as much as a small one, and each person who has the app could fill the database.
    /// </summary>
    /// <param name="events">Number of events in the batch.</param>
    /// <param name="bytes">Bytes of its body.</param>
    /// <returns>The permits for <see cref="AcquireEventsFromNetworkAsync"/>.</returns>
    internal static int CostOf(int events, long bytes) => (int)Math.Max(events, bytes / BytesOfAnEvent);

    /// <summary>Takes the cost of a batch from the event limit of a caller network.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="permits">The result of <see cref="CostOf"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    /// <remarks>
    /// The count is capped at the limit itself, because a fixed window refuses to even consider a
    /// request for more permits than it holds; the validator keeps the limit above the largest batch.
    /// </remarks>
    public ValueTask<RateLimitLease> AcquireEventsFromNetworkAsync(string callerKey, int permits, CancellationToken cancellationToken) =>
        _eventsNetwork.AcquireAsync(
            callerKey,
            _eventsNetworkLimit > 0 ? Math.Clamp(permits, 1, _eventsNetworkLimit * NetworksOf(callerKey)) : 1,
            cancellationToken);

    /// <summary>Builds a per-minute limiter partitioned by caller network, or none when the limit is 0.</summary>
    /// <param name="valkeyPrefix">Key prefix in the shared Valkey store.</param>
    /// <param name="perMinute">Permits of one network per minute; 0 switches the limit off.</param>
    /// <param name="store">Optional Valkey store shared across replicas.</param>
    /// <returns>The limiter.</returns>
    private static PartitionedRateLimiter<string> PerNetworkPerMinute(
        string valkeyPrefix,
        int perMinute,
        ValkeyRateLimitStore? store) =>
        perMinute <= 0
            // Switched off: one shared partition, so that no state is kept per network.
            ? PartitionedRateLimiter.Create<string, string>(static _ => RateLimitPartition.GetNoLimiter("off"))
            : PartitionedRateLimiter.Create<string, string>(key =>
                RateLimitPartition.Get(
                    key,
                    partition => ValkeyBackedRateLimiter.FixedWindow(
                        valkeyPrefix + partition,
                        perMinute * NetworksOf(partition),
                        TimeSpan.FromMinutes(1),
                        store)));

    /// <summary>Takes one permit from the direct-open limit of an installation.</summary>
    /// <param name="installId">The installation identifier from the request body.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    public ValueTask<RateLimitLease> AcquireLinkResolveAsync(string installId, CancellationToken cancellationToken) =>
        _linkResolve.AcquireAsync(installId, 1, cancellationToken);

    /// <summary>
    /// Takes one permit from the direct-open limit of a caller network, for a request without an
    /// installation identifier.
    /// </summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    public ValueTask<RateLimitLease> AcquireAnonymousLinkResolveAsync(string callerKey, CancellationToken cancellationToken) =>
        _linkResolveAnonymous.AcquireAsync(callerKey, 1, cancellationToken);

    /// <summary>Takes one permit from the direct-open limit of a caller network.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    public ValueTask<RateLimitLease> AcquireLinkResolveFromNetworkAsync(string callerKey, CancellationToken cancellationToken) =>
        _linkResolveNetwork.AcquireAsync(callerKey, 1, cancellationToken);

    /// <summary>Whether a caller network named so many unknown slugs that it learns nothing about a slug for some time.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the budget of the current minute is spent.</returns>
    /// <remarks>
    /// <c>/v1/resolve-link</c>, <c>/v1/login-hints</c>, and the opens in <c>/v1/events</c> share the budget. It is asked for
    /// also when a slug exists: a refusal only of the unknown ones would say which slugs exist.
    /// </remarks>
    public async ValueTask<bool> IsSlugGuessingBlockedAsync(string callerKey, CancellationToken cancellationToken) =>
        !await HasRoomForAsync(callerKey, unknownSlug: null, cancellationToken);

    /// <summary>Whether a client may see an effect of the look-up of a slug. A slug that it must not know is charged.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="link">The host and the slug that were looked up.</param>
    /// <param name="found">The link that has the slug, or <see langword="null"/>.</param>
    /// <param name="tenantId">The tenant of the SDK key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> when the budget of the current minute was spent before.</returns>
    /// <remarks>
    /// <para>
    /// Asked after each look-up. Requests that arrive together all pass <see cref="IsSlugGuessingBlockedAsync"/> before the
    /// first of them is charged.
    /// </para>
    /// <para>
    /// A slug costs the network something only once in a minute. An app calls <c>/v1/resolve-link</c> and reports the open
    /// too, and many people can tap the same deleted link. Otherwise one such link would spend the budget of their whole
    /// network. A client that guesses learns nothing from the same slug again.
    /// </para>
    /// <para>
    /// A link that is not servable is charged like a slug without a link. If it cost nothing, the rest of the budget would tell
    /// that it exists.
    /// </para>
    /// </remarks>
    public ValueTask<bool> MayTellAsync(
        string callerKey, ReportedLink link, AttributedLink? found, Guid tenantId, CancellationToken cancellationToken) =>
        HasRoomForAsync(
            callerKey,
            found?.IsKnownTo(tenantId) == true ? null : string.Concat(link.Host, "/", link.Slug),
            cancellationToken);

    /// <summary>Whether the budget for unknown slugs has room. An unknown slug takes a place, if it has none yet.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="unknownSlug">The host and the slug, or <see langword="null"/> to take no place.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> when the budget of the current minute was spent before.</returns>
    /// <remarks>
    /// The question and the charge are one step. Otherwise, slugs of the same moment would pass between them. When the budget
    /// is spent, the step is the same for each slug, so the time of the answer does not tell a slug either.
    /// </remarks>
    private async ValueTask<bool> HasRoomForAsync(string callerKey, string? unknownSlug, CancellationToken cancellationToken)
    {
        if (_unknownSlugLimit == 0)
        {
            return true;
        }

        int limit = _unknownSlugLimit * NetworksOf(callerKey);
        TimeSpan window = TimeSpan.FromMinutes(1);

        if (_distributedStore is not null
            && await _distributedStore.TryAcquireDistinctAsync(
                UnknownSlugPrefix + callerKey, limit, window, unknownSlug, cancellationToken) is { } decision)
        {
            return decision.IsAcquired;
        }

        // Without Valkey, each replica counts for itself.
        lock (_unknownSlugs)
        {
            HashSet<string>? named = _unknownSlugs.Get<HashSet<string>>(callerKey);

            if (named?.Count >= limit)
            {
                return false;
            }

            if (unknownSlug is not null)
            {
                named ??= _unknownSlugs.Set(callerKey, new HashSet<string>(StringComparer.Ordinal), window);
                _ = named.Add(unknownSlug);
            }

            return true;
        }
    }

    /// <summary>Takes one permit from the resolve limit of an installation.</summary>
    /// <param name="installId">The installation identifier from the request body.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease. The caller must dispose it and must check
    /// <see cref="RateLimitLease.IsAcquired"/>.</returns>
    public ValueTask<RateLimitLease> AcquireResolveAsync(string installId, CancellationToken cancellationToken) =>
        _resolve.AcquireAsync(installId, 1, cancellationToken);

    /// <summary>Takes one permit per event from the event bucket of an installation.</summary>
    /// <param name="installId">The installation identifier from the request body.</param>
    /// <param name="permits">Number of events in the batch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    /// <remarks>
    /// The batch costs one permit per event, not one per request. A limit of sixty requests a
    /// minute with a hundred events each would be six thousand events a minute, which is not what the
    /// limit intends.
    /// </remarks>
    public ValueTask<RateLimitLease> AcquireEventsAsync(string installId, int permits, CancellationToken cancellationToken) =>
        _events.AcquireAsync(installId, Math.Max(permits, 1), cancellationToken);

    /// <summary>How long a caller that ran out of wrong claim codes should wait.</summary>
    public TimeSpan ClaimCodeFailureWindow => _claimCodeFailureWindow;

    /// <summary>
    /// Whether a caller has presented so many wrong claim codes that further attempts are refused.
    /// </summary>
    /// <remarks>
    /// Read without taking a permit: only a wrong code costs one (<see cref="RegisterClaimCodeFailureAsync"/>), so a
    /// correct code is never refused on account of the caller's own earlier successes.
    /// </remarks>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the budget of the current window is spent.</returns>
    public async ValueTask<bool> IsClaimCodeGuessingBlockedAsync(string callerKey, CancellationToken cancellationToken = default)
    {
        if (_distributedStore is not null
            && await _distributedStore.GetCounterAsync(ClaimCodeFailurePrefix + callerKey, cancellationToken) is { } used)
        {
            return used >= _claimCodeFailurePermitLimit;
        }

        return _claimCodeFailures.GetStatistics(callerKey) is { CurrentAvailablePermits: <= 0 };
    }

    /// <summary>Charges one wrong claim code to a caller (distributed via Valkey when available).</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask RegisterClaimCodeFailureAsync(
        string callerKey,
        CancellationToken cancellationToken = default)
    {
        using RateLimitLease lease = await _claimCodeFailures.AcquireAsync(callerKey, 1, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Takes one permit from the claim code issuance limit of a caller.</summary>
    /// <param name="callerKey">Coarse caller identity, normally the tenant that asked.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    public ValueTask<RateLimitLease> AcquireClaimCodeIssueAsync(string callerKey, CancellationToken cancellationToken) =>
        _claimCodeIssue.AcquireAsync(callerKey, 1, cancellationToken);

    /// <summary>Takes one permit from the S2 login-hint limit of a tenant and caller network.</summary>
    /// <param name="callerKey">Tenant and truncated network prefix of the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease.</returns>
    public ValueTask<RateLimitLease> AcquireLoginHintAsync(string callerKey, CancellationToken cancellationToken) =>
        _loginHint.AcquireAsync(callerKey, 1, cancellationToken);

    /// <summary>Reads the wait suggested by a refused lease.</summary>
    /// <param name="lease">The refused lease.</param>
    /// <returns>The suggested wait, or <see langword="null"/> when the limiter did not offer one.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lease"/> is <see langword="null"/>.</exception>
    public static TimeSpan? RetryAfter(RateLimitLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);

        return lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter) ? retryAfter : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _resolve.Dispose();
        _events.Dispose();
        _claimCodeFailures.Dispose();
        _claimCodeIssue.Dispose();
        _linkResolve.Dispose();
        _linkResolveAnonymous.Dispose();
        _loginHint.Dispose();
        _resolveNetwork.Dispose();
        _eventsNetwork.Dispose();
        _linkResolveNetwork.Dispose();
        _unknownSlugs.Dispose();
        _largeBodies.Dispose();
        _largeBodiesOfANetwork.Dispose();
        _largeBodiesAtWork.Dispose();
    }

    [LoggerMessage(
        EventId = 5304,
        Level = LogLevel.Warning,
        Message = "A request of an SDK came from an address that is not public. All these clients of a tenant share one limit, "
            + "{Networks} times the limit of one network, so one of them can cause HTTP 429 for all others. If a proxy is in front "
            + "of the control plane, it must send X-Forwarded-For, and Kyberware:Control:Network must trust it: UseForwardedHeaders "
            + "is true, KnownNetworks or KnownProxies has the address of the proxy, and ForwardLimit is the number of proxies.")]
    private static partial void LogNoPublicAddress(ILogger logger, int networks);
}
