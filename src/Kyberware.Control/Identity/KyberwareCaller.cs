using System.Security.Claims;

namespace Kyberware.Control.Identity;

/// <summary>
/// The authenticated caller, read from the claims the authentication handlers produced.
/// </summary>
/// <param name="TenantId">Tenant every query and write in this request is scoped to.</param>
/// <param name="ActorId">Identifier of the credential or the user.</param>
/// <param name="ActorType">Kind of actor, as recorded in the audit trail.</param>
/// <param name="Role">The role from <see cref="KyberwareRoles"/>.</param>
/// <param name="Scopes">Granted scopes; empty means the role alone governs.</param>
/// <param name="KeyPrefix">Non-secret prefix of the presented key, safe to log.</param>
/// <param name="TenantCreatedAt">When the tenant was provisioned, for the new-tenant rate limit.</param>
public sealed record KyberwareCaller(
    Guid TenantId,
    Guid? ActorId,
    string ActorType,
    string Role,
    IReadOnlyList<string> Scopes,
    string? KeyPrefix,
    DateTimeOffset? TenantCreatedAt)
{
    /// <summary>Actor type recorded for a control-plane API key.</summary>
    public const string ApiKeyActor = "api_key";

    /// <summary>Actor type recorded for a key embedded in a customer application.</summary>
    public const string SdkKeyActor = "sdk_key";

    /// <summary>Actor type recorded for a person signed in through the identity provider.</summary>
    public const string UserActor = "user";

    /// <summary>Whether the caller holds a scope, treating an empty scope list as role-governed.</summary>
    /// <param name="scope">The scope to look for.</param>
    /// <returns><see langword="true"/> when the operation is within the caller's scopes.</returns>
    public bool HasScope(string scope)
    {
        if (Scopes.Count == 0)
        {
            return true;
        }

        foreach (string granted in Scopes)
        {
            if (string.Equals(granted, scope, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Reads a <see cref="KyberwareCaller"/> out of a principal.
/// </summary>
public static class KyberwareCallerExtensions
{
    /// <summary>
    /// Reads the caller, or <see langword="null"/> when the principal carries no usable tenant.
    /// </summary>
    /// <param name="principal">The authenticated principal.</param>
    /// <returns>The caller, or <see langword="null"/>.</returns>
    /// <remarks>
    /// A principal without a parseable tenant claim yields <see langword="null"/> rather than a
    /// caller scoped to <see cref="Guid.Empty"/>. Everything downstream then refuses the request,
    /// which is the required behaviour: there is no such thing as a request that touches tenant data
    /// without a tenant.
    /// </remarks>
    public static KyberwareCaller? GetKyberwareCaller(this ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        // A principal can carry several identities (an endpoint policy that lists more than one scheme
        // merges them). If they name different tenants the caller has no tenant at all: picking the
        // first would make the answer depend on scheme order.
        Guid tenantId = Guid.Empty;

        foreach (Claim claim in principal.FindAll(KyberwareClaimTypes.TenantId))
        {
            if (!Guid.TryParse(claim.Value, CultureInfo.InvariantCulture, out Guid parsed)
                || parsed == Guid.Empty)
            {
                return null;
            }

            if (tenantId != Guid.Empty && parsed != tenantId)
            {
                return null;
            }

            tenantId = parsed;
        }

        if (tenantId == Guid.Empty)
        {
            return null;
        }

        Guid? actorId = Guid.TryParse(
            principal.FindFirstValue(KyberwareClaimTypes.ActorId),
            CultureInfo.InvariantCulture,
            out Guid parsedActor)
            ? parsedActor
            : null;

        DateTimeOffset? tenantCreatedAt = DateTimeOffset.TryParse(
            principal.FindFirstValue(KyberwareClaimTypes.TenantCreatedAt),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTimeOffset parsedCreatedAt)
            ? parsedCreatedAt
            : null;

        List<string> scopes = [];

        foreach (Claim claim in principal.FindAll(KyberwareClaimTypes.Scope))
        {
            if (!string.IsNullOrWhiteSpace(claim.Value))
            {
                scopes.Add(claim.Value);
            }
        }

        return new KyberwareCaller(
            tenantId,
            actorId,
            principal.FindFirstValue(KyberwareClaimTypes.ActorType) ?? KyberwareCaller.UserActor,
            principal.FindFirstValue(KyberwareClaimTypes.Role) ?? string.Empty,
            scopes,
            principal.FindFirstValue(KyberwareClaimTypes.KeyPrefix),
            tenantCreatedAt);
    }

    /// <summary>
    /// Reads the caller of the current request, throwing when there is none.
    /// </summary>
    /// <param name="httpContext">The request.</param>
    /// <returns>The caller.</returns>
    /// <exception cref="InvalidOperationException">
    /// The request reached a handler without an authenticated tenant, which can only happen if an
    /// endpoint was registered without a policy — the fallback policy exists to make that
    /// impossible, and this is the assertion that proves it.
    /// </exception>
    public static KyberwareCaller RequireKyberwareCaller(this HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        return httpContext.User.GetKyberwareCaller()
            ?? throw new InvalidOperationException(
                "The request has no authenticated tenant. Every control-plane endpoint must carry " +
                "an authorization policy; see KyberwarePolicies.");
    }
}
