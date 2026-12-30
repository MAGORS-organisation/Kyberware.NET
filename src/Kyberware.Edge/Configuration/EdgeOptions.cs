using System.ComponentModel.DataAnnotations;

namespace Kyberware.Edge.Configuration;

/// <summary>
/// Everything the edge reads from the <c>Kyberware:Edge</c> configuration section.
/// </summary>
/// <remarks>
/// <para>
/// The subsections are separate option types bound from their own sections rather than nested
/// properties of this one. That is deliberate: <c>ValidateDataAnnotations</c> does not recurse into
/// a nested object, so a nested <c>AutoRedirectMilliseconds</c> below zero would pass validation and only fail in
/// production. Each type is registered with its own <c>ValidateOnStart</c>, so every value
/// is checked before the first request and the diagnostic names the section it came from.
/// </para>
/// <para>
/// <c>Kyberware:Edge:Cache</c> is deliberately absent. It is bound by <c>Kyberware.Persistence.Fast</c>, which
/// owns the two-level cache, and duplicating it here would create a second source of truth for one
/// key.
/// </para>
/// </remarks>
public sealed class EdgeOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Edge";

    /// <summary>
    /// How many distinct user agent strings the classifier keeps parsed results for.
    /// </summary>
    /// <remarks>
    /// User agent parsing is a regular expression cascade and it sits on the hot path, so the
    /// result is memoised. The cache is bounded because the key space is attacker controlled: a
    /// client can send a fresh user agent on every request, and an unbounded dictionary would be a
    /// memory exhaustion primitive rather than an optimisation.
    /// </remarks>
    [Range(256, 1_000_000)]
    public int UserAgentCacheCapacity { get; set; } = 20_000;

    /// <summary>
    /// Query parameter that switches a request into decision preview mode.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    [RegularExpression("^[a-z_][a-z0-9_]{0,31}$")]
    public string PreviewQueryKey { get; set; } = "_dl";

    /// <summary>Value of <see cref="PreviewQueryKey"/> that requests preview mode.</summary>
    [Required(AllowEmptyStrings = false)]
    public string PreviewQueryValue { get; set; } = "preview";
}

/// <summary>
/// Crawler verification behaviour, bound from <c>Kyberware:Edge:BotDetection</c>.
/// </summary>
public sealed class BotDetectionOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Edge:BotDetection";

    /// <summary>
    /// Whether a user agent claiming to be a crawler is confirmed by reverse DNS.
    /// </summary>
    /// <remarks>
    /// Turning this off makes <c>is_bot</c> a claim rather than a fact, which is acceptable in a
    /// closed test environment and nowhere else: the flag decides whether a click counts towards a
    /// campaign, so an unverified one is a free way to inflate or suppress somebody else's numbers.
    /// </remarks>
    public bool ReverseDnsVerify { get; set; } = true;

    /// <summary>How long a verification verdict stays valid.</summary>
    [Range(1, 1_440)]
    public int CacheTtlMinutes { get; set; } = 60;

    /// <summary>How many verification verdicts are remembered.</summary>
    [Range(64, 1_000_000)]
    public int CacheCapacity { get; set; } = 20_000;

    /// <summary>
    /// How long a request waits for the two DNS lookups behind one verification, in milliseconds.
    /// </summary>
    /// <remarks>
    /// The lookup only runs for a request whose user agent claims to be a crawler, and only on a
    /// cache miss, but it is still I/O on the resolve path, so it is bounded rather than trusted.
    /// Exceeding the budget is a failed verification, never a slow response. The lookup itself runs
    /// until the resolver of the operating system gives up.
    /// </remarks>
    [Range(50, 5_000)]
    public int VerificationTimeoutMilliseconds { get; set; } = 750;
}

/// <summary>
/// The claim codes the iOS interstitial issues, bound from <c>Kyberware:Edge:ClaimCode</c>.
/// </summary>
/// <remarks>
/// <para>
/// The control plane's <c>Kyberware:Attribution:ClaimCode</c> governs redemption and the codes a server
/// of the tenant asks for through <c>POST /api/v1/claim-codes</c>; this section governs the codes the edge
/// prints on the page. The two processes do not share configuration, so the edge has its own pair of
/// keys. When the control plane has claim codes switched off, every code is unredeemable and
/// <see cref="Enabled"/> belongs off too.
/// </para>
/// <para>
/// <c>Kyberware:Edge:Interstitial:ShowClaimCode</c> and <c>Kyberware:Edge:Interstitial:Enabled</c> are
/// honoured as well: a code that will not be shown is never stored, because a stored code that nobody
/// holds is only something to guess.
/// </para>
/// </remarks>
public sealed class EdgeClaimCodeOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Edge:ClaimCode";

    /// <summary>Default of <see cref="TtlMinutes"/>: one hour.</summary>
    public const int DefaultTtlMinutes = 60;

    /// <summary>Whether the interstitial issues claim codes at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// How long an issued code stays redeemable, in minutes. The page states the figure to the user.
    /// </summary>
    /// <remarks>
    /// A six character code carries about 28 bits, so the short life is part of what makes it safe to
    /// use at all. The floor is five minutes because the code has to outlive an App Store download and a
    /// first launch; the ceiling matches the control plane's.
    /// </remarks>
    [Range(5, 1_440)]
    public int TtlMinutes { get; set; } = DefaultTtlMinutes;

    /// <summary>Time to live as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan Ttl => TimeSpan.FromMinutes(TtlMinutes);
}

/// <summary>
/// Geographic lookup behaviour, bound from <c>Kyberware:Edge:GeoIp</c>.
/// </summary>
/// <remarks>
/// The rule is absolute: the resolve path makes no outbound third-party call, geographic lookup
/// included. The database is therefore a local file that is read into memory, and
/// <see cref="AutoUpdate"/> means "notice that the file on disk was replaced", not "download it".
/// The control plane downloads it (<c>Kyberware:Workers:GeoIpUpdate</c>), or the operator does.
/// </remarks>
public sealed class GeoIpOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Edge:GeoIp";

    /// <summary>Provider identifier. Only <c>MaxMindMmap</c> and <c>None</c> are implemented.</summary>
    [Required(AllowEmptyStrings = false)]
    [RegularExpression("^(MaxMindMmap|None)$")]
    public string Provider { get; set; } = "MaxMindMmap";

    /// <summary>
    /// Path to the GeoLite2 or GeoIP2 database file, a City or a Country edition. Empty means that the
    /// deployment has no database. A missing or unreadable file is not an error: country becomes
    /// <see langword="null"/>, geo-dependent rules fall through to the default rule and a metric is
    /// raised instead.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>Whether the background job watches the file and swaps in a replaced database.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>How often the background job looks at the file.</summary>
    [Range(1, 1_440)]
    public int RefreshMinutes { get; set; } = 5;
}

/// <summary>
/// Response header policy, bound from <c>Kyberware:Edge:Security</c>.
/// </summary>
public sealed class SecurityHeaderOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Edge:Security";

    /// <summary>Whether the security headers are written. Only a test harness turns this off.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// <c>max-age</c> of the HSTS header, in seconds. The header is only written for a request that
    /// arrived over TLS, so a plain-HTTP development host never pins itself.
    /// </summary>
    [Range(0, 63_072_000)]
    public int HstsMaxAgeSeconds { get; set; } = 31_536_000;

    /// <summary>Whether the HSTS header covers subdomains.</summary>
    public bool HstsIncludeSubDomains { get; set; } = true;
}

/// <summary>
/// Reverse proxy handling, bound from <c>Kyberware:Edge:Network</c>.
/// </summary>
/// <remarks>
/// The client address is not cosmetic here. It is the rate limiting partition key, the input
/// to the hashed identifier in the click stream and the geographic lookup key, so believing
/// a forwarded header from an untrusted peer would let a client pick its own rate limit bucket. The
/// header is therefore only honoured when the immediate peer is a configured proxy.
/// </remarks>
public sealed class NetworkOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Edge:Network";

    /// <summary>Whether <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> are honoured.</summary>
    public bool UseForwardedHeaders { get; set; }

    /// <summary>How many proxy hops to walk back through the forwarded chain.</summary>
    [Range(1, 16)]
    public int ForwardLimit { get; set; } = 1;

    /// <summary>Addresses of trusted proxies.</summary>
    public IList<string> KnownProxies { get; } = [];

    /// <summary>Trusted proxy networks in CIDR notation, for example <c>10.0.0.0/8</c>.</summary>
    public IList<string> KnownNetworks { get; } = [];
}
