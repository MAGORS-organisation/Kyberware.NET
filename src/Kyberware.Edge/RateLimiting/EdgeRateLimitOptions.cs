using System.ComponentModel.DataAnnotations;

namespace Kyberware.Edge.RateLimiting;

/// <summary>
/// The edge half of <c>Kyberware:RateLimits</c>.
/// </summary>
/// <remarks>
/// <para>
/// The two resolve limits are separate on purpose and that separation is the single most important
/// property of the edge rate limits. A campaign that goes viral produces a burst of <em>successful</em> resolves;
/// if the anti-enumeration budget shared a counter with it, the burst would exhaust the budget and
/// the enumeration defence would switch itself off exactly when the service is most visible.
/// </para>
/// <para>
/// The limit over all resolves is keyed by network prefix rather than by address — /24 for IPv4, /48 for IPv6 — because an
/// attacker with a single IPv6 allocation otherwise has 2^80 free buckets. The budget for 404 is keyed by address, with the
/// /64 for IPv6, and by host. It can end in a ban, and a ban of a network also hits people who did nothing. So the network has
/// a budget of its own for 404, which is five times as large.
/// </para>
/// </remarks>
public sealed class EdgeRateLimitOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:RateLimits:Edge";

    /// <summary>
    /// Whether the resolve and QR limiters are installed. Off is only ever right for a load test that
    /// is measuring something else. The 404 budget (<see cref="NotFound"/>) stays on either way; a
    /// load test raises its limits instead.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Sliding window over every resolve request, keyed by network prefix.</summary>
    public ResolveRateLimitOptions Resolve { get; set; } = new();

    /// <summary>Token bucket over resolve requests that ended in 404, keyed by address and host. The network has five times as much.</summary>
    public NotFoundRateLimitOptions NotFound { get; set; } = new();

    /// <summary>Sliding window over QR rendering, keyed by address.</summary>
    public QrRateLimitOptions Qr { get; set; } = new();
}

/// <summary>
/// Sliding window for <c>GET /{slug}</c>, bound from <c>Kyberware:RateLimits:Edge:Resolve</c>.
/// </summary>
public sealed class ResolveRateLimitOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:RateLimits:Edge:Resolve";

    /// <summary>Requests permitted per window. Default: 600.</summary>
    [Range(1, 1_000_000)]
    public int PermitsPerWindow { get; set; } = 600;

    /// <summary>Window length in seconds. Default: 60.</summary>
    [Range(1, 3_600)]
    public int WindowSeconds { get; set; } = 60;

    /// <summary>
    /// Segments the window is divided into. More segments make the window slide more smoothly at the
    /// cost of one counter each.
    /// </summary>
    [Range(1, 60)]
    public int SegmentsPerWindow { get; set; } = 6;
}

/// <summary>
/// Token bucket and shadow ban for resolve requests that ended in 404, bound from
/// <c>Kyberware:RateLimits:Edge:NotFound</c>.
/// </summary>
public sealed class NotFoundRateLimitOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:RateLimits:Edge:NotFound";

    /// <summary>Tokens replenished per period. Default: 20 per minute.</summary>
    [Range(1, 100_000)]
    public int TokensPerPeriod { get; set; } = 20;

    /// <summary>Replenishment period in seconds. Default: 60.</summary>
    [Range(1, 3_600)]
    public int ReplenishmentPeriodSeconds { get; set; } = 60;

    /// <summary>Bucket capacity, which is the permitted burst. Default: 40.</summary>
    [Range(1, 100_000)]
    public int Burst { get; set; } = 40;

    /// <summary>
    /// How long an address stays shadow banned on a host once it has drained the bucket. Default: 15 minutes.
    /// </summary>
    /// <remarks>
    /// A shadow banned client is answered with the same 404 body as any other miss and the database is
    /// not consulted, so the scan costs the attacker exactly as much as before and costs the service
    /// nothing.
    /// </remarks>
    [Range(1, 1_440)]
    public int ShadowBanMinutes { get; set; } = 15;

    /// <summary>
    /// How many bans, and how many budgets without Valkey, this node keeps. It drops the ones that say nothing anymore first.
    /// </summary>
    [Range(64, 10_000_000)]
    public int TrackedPrefixCapacity { get; set; } = 50_000;
}

/// <summary>
/// Sliding window for <c>GET /{slug}/qr</c>, bound from <c>Kyberware:RateLimits:Edge:Qr</c>.
/// </summary>
/// <remarks>
/// QR rendering is a rasterisation, not a lookup, so its limit is an order of magnitude tighter than
/// the resolve limit and is keyed by the full address rather than by prefix.
/// </remarks>
public sealed class QrRateLimitOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:RateLimits:Edge:Qr";

    /// <summary>Requests permitted per window. Default: 30.</summary>
    [Range(1, 100_000)]
    public int PermitsPerWindow { get; set; } = 30;

    /// <summary>Window length in seconds. Default: 60.</summary>
    [Range(1, 3_600)]
    public int WindowSeconds { get; set; } = 60;

    /// <summary>Segments the window is divided into.</summary>
    [Range(1, 60)]
    public int SegmentsPerWindow { get; set; } = 6;
}
