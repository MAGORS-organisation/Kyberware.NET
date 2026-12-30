using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Identity;

/// <summary>Says if the credential of a request that is still open is valid now.</summary>
/// <remarks>
/// Authentication checks a credential when a request starts. An answer that lasts for minutes, for example a stream, repeats
/// the check, because somebody can revoke the key or suspend the tenant in the meantime. It reads the database and not
/// <see cref="KyberwareCredentialCache"/>.
/// </remarks>
/// <param name="db">The control-plane context, in the scope of the tenant.</param>
/// <param name="tokens">The options of the tokens of the identity provider.</param>
/// <param name="timeProvider">Clock.</param>
public sealed class LiveCredential(
    KyberwareDbContext db,
    IOptionsMonitor<JwtBearerOptions> tokens,
    TimeProvider timeProvider)
{
    /// <summary>Checks the API key or the token of the request, and its tenant.</summary>
    /// <param name="context">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> when a new request with the same credential would be refused.</returns>
    public async Task<bool> IsValidAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        KyberwareCaller caller = context.RequireKyberwareCaller();
        DateTimeOffset now = timeProvider.GetUtcNow();
        IQueryable<Tenant> tenant = db.Tenants
            .AsNoTracking()
            .Where(t => t.Id == caller.TenantId && t.Status == TenantStatuses.Active);

        if (caller.ActorType == KyberwareCaller.UserActor)
        {
            return !IsExpired(context, now) && await tenant.AnyAsync(cancellationToken);
        }

        // The filter of the model hides a revoked key.
        return await tenant.AnyAsync(
            t => db.ApiKeys.Any(key =>
                key.TenantId == t.Id && key.Id == caller.ActorId && (key.ExpiresAt == null || key.ExpiresAt > now)),
            cancellationToken);
    }

    /// <summary>Whether the token of a person ended, with the same tolerance for the clocks as at the start of a request.</summary>
    private bool IsExpired(HttpContext context, DateTimeOffset now) =>
        context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties?.ExpiresUtc is not { } end
        || end + tokens.Get(KyberwareAuthenticationSchemes.Oidc).TokenValidationParameters.ClockSkew <= now;
}
