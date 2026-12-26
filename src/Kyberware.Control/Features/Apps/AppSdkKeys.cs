using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kyberware.Control.Features.Apps;

/// <summary>
/// <c>POST</c>, <c>GET</c> and <c>DELETE /api/v1/apps/{id}/sdk-keys</c>.
/// </summary>
/// <remarks>
/// <para>
/// An SDK key ships inside an APK or an IPA, so it must be assumed extractable. Its value comes from
/// being bound to one application and one tenant and from being rate limited, not from being hidden.
/// What keeps an extracted key harmless is the authentication scheme it routes to: only the SDK
/// ingestion policy accepts that scheme, and no policy that writes configuration lists it. No
/// confusion of roles or scopes can change that, because authorization rejects the scheme before it
/// reads a claim.
/// </para>
/// <para>
/// The secret is nevertheless hashed with Argon2id and shown exactly once, like a control-plane key.
/// There is no reason for the weaker credential to have weaker cryptography, and it means a database
/// dump yields no working keys of either kind.
/// </para>
/// </remarks>
public static class AppSdkKeys
{
    /// <summary>The order of the SDK keys of an application: newest first.</summary>
    internal static readonly PageOrder<SdkKey> Order =
        PageOrder.Descending("sdk-keys", (SdkKey k) => k.CreatedAt, k => k.Id);

    /// <summary>Lists the keys issued for one application.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="page">Which page.</param>
    /// <param name="apps">Application storage, which scopes the lookup to the tenant.</param>
    /// <param name="db">The control-plane context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys, without their secrets.</returns>
    public static async Task<IResult> ListAsync(
        Guid id,
        [AsParameters] PageQuery page,
        AppRepository apps,
        KyberwareDbContext db,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(db);

        if (await apps.GetAsync(id, cancellationToken) is null)
        {
            return KyberwareProblem.NotFound("There is no application with that identifier.");
        }

        PagedResponse<SdkKey> keys = await db.SdkKeys
            .AsNoTracking()
            .Where(k => k.AppId == id)
            .ToPageAsync(Order, page.Request, cancellationToken);

        return TypedResults.Ok(keys.Map(static key => new SdkKeyResponse
        {
            Id = key.Id,
            AppId = key.AppId,
            Prefix = key.KeyPrefix,
            IsActive = key.IsActive,
            CreatedAt = key.CreatedAt,
        }));
    }

    /// <summary>Issues a key for one application.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="apps">Application storage, which scopes the lookup to the tenant.</param>
    /// <param name="db">The control-plane context.</param>
    /// <param name="factory">Mints the key.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>201 with the secret, shown exactly once.</returns>
    public static async Task<IResult> CreateAsync(
        Guid id,
        HttpContext http,
        AppRepository apps,
        KyberwareDbContext db,
        KyberwareSdkKeyFactory factory,
        AuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(audit);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        if (await apps.GetAsync(id, cancellationToken) is null)
        {
            return KyberwareProblem.NotFound("There is no application with that identifier.");
        }

        (string token, string prefix, byte[] hash) = factory.Create();

        SdkKey key = new()
        {
            TenantId = caller.TenantId,
            AppId = id,
            KeyPrefix = prefix,
            Hash = hash,
            IsActive = true,
        };

        // The audit entry records the non-secret prefix, never the key. A trail that carried the
        // credential would turn every operator with read access to it into a holder of every key ever
        // issued.
        await audit.RecordAsync(
            async cancellation =>
            {
                db.SdkKeys.Add(key);
                return await db.SaveChangesAsync(cancellation);
            },
            _ => AdministrativeAudit.Entry(
                caller,
                AuditActions.SdkKeyCreated,
                AuditActions.SdkKeySubject,
                key.Id.ToString(),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["app_id"] = id.ToString(),
                    ["prefix"] = prefix,
                }),
            cancellationToken);

        return TypedResults.Created(
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/apps/{id}/sdk-keys/{key.Id}"),
            new SdkKeyCreatedResponse
            {
                Id = key.Id,
                AppId = id,
                Secret = token,
                Prefix = prefix,
                CreatedAt = key.CreatedAt,
            });
    }

    /// <summary>Revokes a key.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="keyId">The key identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="apps">Application storage, which scopes the lookup to the tenant.</param>
    /// <param name="db">The control-plane context.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="credentialCache">Drops any cached verification entry for the revoked key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204, or 404.</returns>
    /// <remarks>
    /// The row is kept and switched off rather than deleted, so that the audit entries referring to
    /// it keep referring to something that exists. The authentication lookup requires
    /// <c>is_active</c> and revocations invalidate the verification cache immediately.
    /// </remarks>
    public static async Task<IResult> RevokeAsync(
        Guid id,
        [FromRoute(Name = "key_id")] Guid keyId,
        HttpContext http,
        AppRepository apps,
        KyberwareDbContext db,
        AuditLogWriter audit,
        KyberwareCredentialCache credentialCache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(credentialCache);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        if (await apps.GetAsync(id, cancellationToken) is null)
        {
            return KyberwareProblem.NotFound("There is no application with that identifier.");
        }

        SdkKey? revoked = await audit.RecordAsync(
            async cancellation =>
            {
                SdkKey? key = await db.SdkKeys
                    .FirstOrDefaultAsync(k => k.Id == keyId && k.AppId == id, cancellation);

                if (key is not null)
                {
                    key.IsActive = false;
                    await db.SaveChangesAsync(cancellation);
                }

                return key;
            },
            key => key is null
                ? null
                : AdministrativeAudit.Entry(
                    caller,
                    AuditActions.SdkKeyRevoked,
                    AuditActions.SdkKeySubject,
                    key.Id.ToString(),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["app_id"] = id.ToString(),
                        ["prefix"] = key.KeyPrefix,
                    }),
            cancellationToken);

        if (revoked is null)
        {
            return KyberwareProblem.NotFound("There is no key with that identifier.");
        }

        await credentialCache.InvalidateKeyAsync(revoked.Id, CancellationToken.None);

        return TypedResults.NoContent();
    }
}
