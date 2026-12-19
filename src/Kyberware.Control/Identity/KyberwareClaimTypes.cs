namespace Kyberware.Control.Identity;

/// <summary>
/// Claim types the control plane puts on an authenticated principal.
/// </summary>
/// <remarks>
/// Short, private names rather than the SOAP-era URIs of <c>ClaimTypes</c>: these claims never leave
/// the process, and a short name keeps the principal small enough that logging it whole is not a
/// mistake waiting to happen.
/// </remarks>
public static class KyberwareClaimTypes
{
    /// <summary>The tenant every query and write in this request is scoped to.</summary>
    public const string TenantId = "kyberware:tenant";

    /// <summary>Instant the tenant was provisioned, for the new-tenant rate limit.</summary>
    public const string TenantCreatedAt = "kyberware:tenant_created_at";

    /// <summary>Identifier of the credential itself: an API key row, an SDK key row, or a user.</summary>
    public const string ActorId = "kyberware:actor";

    /// <summary>Kind of actor recorded in the audit trail: <c>api_key</c>, <c>sdk_key</c> or <c>user</c>.</summary>
    public const string ActorType = "kyberware:actor_type";

    /// <summary>The role from <see cref="KyberwareRoles"/>.</summary>
    public const string Role = "kyberware:role";

    /// <summary>One entry per granted scope from <see cref="KyberwareScopes"/>.</summary>
    public const string Scope = "kyberware:scope";

    /// <summary>Application an SDK key is bound to.</summary>
    public const string AppId = "kyberware:app";

    /// <summary>Non-secret prefix of the presented key, safe to log.</summary>
    public const string KeyPrefix = "kyberware:key_prefix";
}
