using System.Threading.RateLimiting;

using Kyberware.Persistence.Fast.Caching;

namespace Kyberware.Edge.RateLimiting;

/// <summary>
/// The two request limits of the edge node: short links and QR codes. All replicas count together in Valkey. Without
/// Valkey, each replica counts for itself.
/// </summary>
/// <remarks>
/// <para>
/// The middleware asks <see cref="PartitionedRateLimiter{TResource}.AttemptAcquire"/> first, which cannot wait, and
/// <see cref="PartitionedRateLimiter{TResource}.AcquireAsync"/> only after a refusal. So the first question is refused
/// while Valkey is available. If the replica answered it from a counter of its own, each replica would permit the whole
/// limit before it asks Valkey.
/// </para>
/// <para>
/// While Valkey answers, no object stays for a network. The visitors choose the networks, and a busy node sees tens of
/// thousands of them in a minute.
/// </para>
/// </remarks>
internal sealed class EdgeRequestLimiter : PartitionedRateLimiter<HttpContext>
{
    private static readonly RateLimitLease Permitted = new Lease(isAcquired: true, retryAfter: null);
    private static readonly RateLimitLease AskValkey = new Lease(isAcquired: false, retryAfter: null);

    private readonly IIpHasher _hasher;
    private readonly NotFoundEnumerationGuard _guard;
    private readonly ValkeyRateLimitStore _valkey;
    private readonly SlidingWindow _resolve;
    private readonly SlidingWindow _qr;
    private readonly PartitionedRateLimiter<EdgeRateLimitPartition> _local;

    /// <summary>Creates the limiter.</summary>
    /// <param name="options">The limits.</param>
    /// <param name="hasher">Reduces an address to its network.</param>
    /// <param name="guard">Asks for the shadow bans in the same round trip.</param>
    /// <param name="valkey">The shared counters.</param>
    public EdgeRequestLimiter(
        EdgeRateLimitOptions options,
        IIpHasher hasher,
        NotFoundEnumerationGuard guard,
        ValkeyRateLimitStore valkey)
    {
        _hasher = hasher;
        _guard = guard;
        _valkey = valkey;
        _resolve = new SlidingWindow(
            "edge:resolve:", options.Resolve.PermitsPerWindow, TimeSpan.FromSeconds(options.Resolve.WindowSeconds), options.Resolve.SegmentsPerWindow);
        _qr = new SlidingWindow(
            "edge:qr:", options.Qr.PermitsPerWindow, TimeSpan.FromSeconds(options.Qr.WindowSeconds), options.Qr.SegmentsPerWindow);

        // The factory of the framework gives all networks one timer. A limiter of our own for each network has its own.
        _local = PartitionedRateLimiter.Create<EdgeRateLimitPartition, EdgeRateLimitPartition>(partition =>
            RateLimitPartition.GetSlidingWindowLimiter(partition, key =>
            {
                SlidingWindow window = WindowOf(key.Kind);

                return new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = window.Permits,
                    Window = window.Length,
                    SegmentsPerWindow = window.Segments,
                    QueueLimit = 0,
                };
            }));
    }

    /// <inheritdoc />
    public override RateLimiterStatistics? GetStatistics(HttpContext resource) => null;

    /// <inheritdoc />
    protected override RateLimitLease AttemptAcquireCore(HttpContext resource, int permitCount)
    {
        EdgeRateLimitKind kind = EdgeRateLimitPartitions.Classify(resource.Request.Method, resource.Request.Path);

        // Health probes, association files and static files. A probe that gets 429 takes the node out of rotation in the
        // traffic peak that it has to survive.
        if (kind == EdgeRateLimitKind.Unlimited)
        {
            return Permitted;
        }

        return _valkey.IsAvailable ? AskValkey : _local.AttemptAcquire(PartitionOf(kind, resource), permitCount);
    }

    /// <inheritdoc />
    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(
        HttpContext resource,
        int permitCount,
        CancellationToken cancellationToken)
    {
        EdgeRateLimitKind kind = EdgeRateLimitPartitions.Classify(resource.Request.Method, resource.Request.Path);

        if (kind == EdgeRateLimitKind.Unlimited)
        {
            return Permitted;
        }

        EdgeRateLimitPartition partition = PartitionOf(kind, resource);
        SlidingWindow window = WindowOf(kind);

        // Before the limit and without a wait. Both questions travel together, so the visitor waits for one round trip.
        // A QR code needs no answer about the ban: its route says nothing about a slug.
        if (kind == EdgeRateLimitKind.Resolve)
        {
            _guard.StartLookup(resource, partition.Key);
        }

        ValkeyRateLimitDecision? decision = await _valkey.TryAcquireSlidingWindowAsync(
            window.Prefix + partition.Key,
            window.Permits,
            window.Length,
            window.Segments,
            permitCount,
            cancellationToken);

        return decision is { } answer
            ? answer.IsAcquired ? Permitted : new Lease(isAcquired: false, answer.RetryAfter)
            : _local.AttemptAcquire(partition, permitCount);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _local.Dispose();
        }

        base.Dispose(disposing);
    }

    private SlidingWindow WindowOf(EdgeRateLimitKind kind) => kind == EdgeRateLimitKind.Resolve ? _resolve : _qr;

    private EdgeRateLimitPartition PartitionOf(EdgeRateLimitKind kind, HttpContext context) => new(
        kind,
        kind == EdgeRateLimitKind.Resolve
            ? EdgeRateLimitPartitions.NetworkKey(_hasher, context.Connection.RemoteIpAddress)
            : EdgeRateLimitPartitions.AddressKey(context.Connection.RemoteIpAddress));

    private sealed record SlidingWindow(string Prefix, int Permits, TimeSpan Length, int Segments);

    private sealed class Lease(bool isAcquired, TimeSpan? retryAfter) : RateLimitLease
    {
        private static readonly string[] RetryAfterOnly = [MetadataName.RetryAfter.Name];

        public override bool IsAcquired { get; } = isAcquired;

        public override IEnumerable<string> MetadataNames => retryAfter.HasValue ? RetryAfterOnly : [];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            bool known = retryAfter.HasValue && string.Equals(metadataName, MetadataName.RetryAfter.Name, StringComparison.Ordinal);
            metadata = known ? retryAfter!.Value : null;

            return known;
        }
    }
}
