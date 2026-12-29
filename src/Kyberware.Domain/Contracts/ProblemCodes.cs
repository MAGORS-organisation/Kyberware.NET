using System.Collections.Immutable;

namespace Kyberware.Domain.Contracts;

/// <summary>
/// Stable identifiers used as the <c>type</c> member of an RFC 9457 problem document.
/// </summary>
/// <remarks>
/// These strings are part of the public API surface. Integrators branch on them, so they are
/// versioned like any other contract: a code may be added, but an existing one never changes
/// meaning and never disappears without a major version. The URI is an identifier: nobody has to be
/// able to open it. The OpenAPI document has the list of them.
/// </remarks>
public static class ProblemCodes
{
    /// <summary>Base URI that every problem type is derived from.</summary>
    public const string Base = "https://kyberware.net/problems/";

    /// <summary>Request body or query failed validation. Carries an <c>errors</c> extension.</summary>
    public const string ValidationFailed = Base + "validation-failed";

    /// <summary>The requested slug is already taken on the target domain.</summary>
    public const string SlugTaken = Base + "slug-taken";

    /// <summary>The slug is syntactically invalid or reserved.</summary>
    public const string SlugInvalid = Base + "slug-invalid";

    /// <summary>The target URL failed the safety policy.</summary>
    public const string UnsafeTarget = Base + "unsafe-target";

    /// <summary>A rate limit was exceeded. Carries <c>Retry-After</c>.</summary>
    public const string RateLimited = Base + "rate-limited";

    /// <summary>The routing rule set has no default rule, so it cannot be stored.</summary>
    public const string MissingDefaultRule = Base + "missing-default-rule";

    /// <summary>The routing rule set is otherwise invalid. Carries an <c>errors</c> extension.</summary>
    public const string InvalidRoutingRules = Base + "invalid-routing-rules";

    /// <summary>The domain cannot be switched on before its DNS TXT record proves its ownership.</summary>
    public const string DomainNotVerified = Base + "domain-not-verified";

    /// <summary>
    /// The host is already registered, possibly by another tenant. When a DNS TXT record can prove that it belongs
    /// to the caller, the extensions <c>ownership_txt_host</c> and <c>ownership_txt_value</c> name the record.
    /// </summary>
    public const string DomainTaken = Base + "domain-taken";

    /// <summary>
    /// The domain still serves links, so it cannot be removed. Delete or move the links
    /// first; short URLs already in circulation would otherwise stop resolving with no trace of why.
    /// </summary>
    public const string DomainInUse = Base + "domain-in-use";

    /// <summary>
    /// An <c>Idempotency-Key</c> cannot be honoured: it was reused for a different request, its first
    /// request is still running, or its first request issued a credential whose secret is shown only
    /// once (extension <c>reason</c> = <c>one_time_secret</c>, with <c>issued_id</c>).
    /// </summary>
    public const string IdempotencyConflict = Base + "idempotency-conflict";

    /// <summary>The supplied credential is missing, malformed or expired.</summary>
    public const string Unauthorized = Base + "unauthorized";

    /// <summary>The credential is valid but lacks the scope this operation needs.</summary>
    public const string Forbidden = Base + "forbidden";

    /// <summary>The claim code is unknown, already consumed or past its TTL.</summary>
    public const string ClaimCodeInvalid = Base + "claim-code-invalid";

    /// <summary>
    /// The link is quarantined after an abuse report or a failed safety check. Its tenant can read it, but not
    /// change, archive or delete it, until an operator releases it.
    /// </summary>
    public const string LinkQuarantined = Base + "link-quarantined";

    /// <summary>A dependency the request needs is unavailable; the caller may retry.</summary>
    public const string DependencyUnavailable = Base + "dependency-unavailable";

    /// <summary>
    /// The resource changed between the caller's read and its write (a concurrent edit, or an
    /// abuse quarantine), so the write was refused rather than allowed to reverse the newer
    /// change. Read again and retry with the current state.
    /// </summary>
    public const string WriteConflict = Base + "write-conflict";

    /// <summary>
    /// The link's resolve-time fields are together larger than the covering index can hold;
    /// shorten the target URL, the expired URL, the title, the UTM set or the rules.
    /// </summary>
    public const string LinkTooLarge = Base + "link-too-large";

    /// <summary>
    /// An application with this platform and bundle identifier is already registered in the
    /// tenant. Update the existing registration instead of adding a second one.
    /// </summary>
    public const string AppTaken = Base + "app-taken";

    /// <summary>The tenant already has as many of these resources as it can have, or one of its domains has as many applications.</summary>
    public const string QuotaExceeded = Base + "quota-exceeded";

    /// <summary>
    /// The addressed resource does not exist. For a path that the server does not have, the extension <c>reason</c> is
    /// <c>unknown_path</c>.
    /// </summary>
    public const string NotFound = Base + "not-found";

    /// <summary>The path does not accept this method. The <c>Allow</c> header has the permitted methods.</summary>
    public const string MethodNotAllowed = Base + "method-not-allowed";

    /// <summary>The route does not accept the media type of the body.</summary>
    public const string UnsupportedMediaType = Base + "unsupported-media-type";

    /// <summary>The body is larger than the route accepts.</summary>
    public const string PayloadTooLarge = Base + "payload-too-large";

    /// <summary>The tenant slug is, or was, in use.</summary>
    public const string TenantSlugTaken = Base + "tenant-slug-taken";

    /// <summary>The installation permits only one tenant.</summary>
    public const string SingleTenantLimit = Base + "single-tenant-limit";

    /// <summary>The tenant has as many open analytics streams as it can have.</summary>
    public const string TooManyStreams = Base + "too-many-streams";

    /// <summary>The CLI client is older than the API of this server.</summary>
    public const string ClientTooOld = Base + "client-too-old";

    /// <summary>The control plane failed. The request can be correct.</summary>
    public const string InternalError = Base + "internal-error";

    /// <summary>
    /// Every identifier declared above, in declaration order.
    /// </summary>
    /// <remarks>
    /// The set exists so that the published OpenAPI document can enumerate the codes an integrator
    /// may have to branch on. Without it the identifiers would be discoverable only by
    /// reading this file or by provoking each failure against a running server. A new code is added
    /// here in the same change that declares it; nothing else in the product is allowed to keep a
    /// second copy of the list.
    /// </remarks>
    public static readonly ImmutableArray<string> All =
    [
        ValidationFailed,
        SlugTaken,
        SlugInvalid,
        UnsafeTarget,
        RateLimited,
        MissingDefaultRule,
        InvalidRoutingRules,
        DomainNotVerified,
        DomainTaken,
        DomainInUse,
        IdempotencyConflict,
        Unauthorized,
        Forbidden,
        ClaimCodeInvalid,
        LinkQuarantined,
        DependencyUnavailable,
        WriteConflict,
        LinkTooLarge,
        AppTaken,
        QuotaExceeded,
        NotFound,
        MethodNotAllowed,
        UnsupportedMediaType,
        PayloadTooLarge,
        TenantSlugTaken,
        SingleTenantLimit,
        TooManyStreams,
        ClientTooOld,
        InternalError,
    ];
}
