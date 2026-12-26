using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Kyberware.Crypto;

using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.ApiKeys;

/// <summary>
/// <c>GET</c>, <c>POST</c> and <c>DELETE /api/v1/api-keys</c>.
/// </summary>
/// <remarks>
/// <para>
/// The secret is returned by the create call and by nothing else. Only an Argon2id hash is stored,
/// so a lost key is replaced rather than recovered, and a database dump yields no working
/// credentials. That is not an inconvenience to be worked around: an engine that could show a key a
/// second time would be an engine whose database contains keys.
/// </para>
/// <para>
/// A key carries a role and, optionally, a narrower scope list. The two are an AND, never an OR: the
/// role sets the ceiling and the scopes lower it, so a key with the admin role and the single scope
/// <c>links:read</c> can read links and nothing else — which is what makes a key issued to a
/// reporting job safe to leave in a scheduler.
/// </para>
/// </remarks>
public static class ManageApiKeys
{
    /// <summary>Longest key name accepted.</summary>
    private const int MaxNameLength = 200;

    /// <summary>Lists the tenant's keys, without their secrets.</summary>
    /// <param name="includeRevoked">Whether revoked keys are in the list too.</param>
    /// <param name="page">Which page.</param>
    /// <param name="keys">Key storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys, newest first.</returns>
    public static async Task<IResult> ListAsync(
        [FromQuery(Name = "include_revoked")] bool? includeRevoked,
        [AsParameters] PageQuery page,
        ApiKeyRepository keys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);

        PagedResponse<ApiKey> rows =
            await keys.ListAsync(includeRevoked ?? false, page.Request, cancellationToken);

        return TypedResults.Ok(rows.Map(static row => new ApiKeyResponse
        {
            Id = row.Id,
            Name = row.Name,
            Prefix = row.Prefix,
            Role = row.Role,
            Scopes = row.Scopes,
            LastUsedAt = row.LastUsedAt,
            ExpiresAt = row.ExpiresAt,
            RevokedAt = row.RevokedAt,
            CreatedAt = row.CreatedAt,
        }));
    }

    /// <summary>Issues a key.</summary>
    /// <param name="request">The key to issue.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="keys">Key storage.</param>
    /// <param name="hasher">Mints the key and its Argon2id hash.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="timeProvider">Clock, used to reject an expiry already in the past.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>201 with the secret, shown exactly once.</returns>
    /// <remarks>
    /// A caller may not issue a key more powerful than their own. Without that rule an editor could
    /// mint an owner key and hold every capability the role system was meant to withhold, which is
    /// privilege escalation through the credential endpoint rather than through the policies.
    /// </remarks>
    public static async Task<IResult> CreateAsync(
        CreateApiKeyRequest request,
        HttpContext http,
        ApiKeyRepository keys,
        ApiKeyHasher hasher,
        AuditLogWriter audit,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(timeProvider);

        KyberwareCaller caller = http.RequireKyberwareCaller();
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        string name = request.Name?.Trim() ?? string.Empty;

        if (name.Length == 0 || name.Length > MaxNameLength)
        {
            errors["name"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A name is required so that a key can be identified without revealing it, and "
                    + $"may be at most {MaxNameLength} characters."),
            ];
        }

        string role = request.Role?.Trim().ToLowerInvariant() ?? string.Empty;

        if (!KyberwareRoles.IsKnown(role))
        {
            errors["role"] = ["The role must be owner, admin, editor or viewer."];
        }
        else if (KyberwareRoles.Rank(role) > KyberwareRoles.Rank(caller.Role))
        {
            errors["role"] =
            [
                "A key may not be issued with a role stronger than the role of the credential "
                + "issuing it.",
            ];
        }

        List<string> scopes = [];

        // Without scopes, a key can do all that its role permits. A client that sends null by mistake must not get
        // that. An absent member and an empty list say it on purpose.
        if (request.Scopes is null)
        {
            errors["scopes"] =
            [
                "The value cannot be null. Leave the member out, or send an empty list, for a key that can do all "
                + "that its role permits.",
            ];
        }

        foreach (string scope in request.Scopes ?? [])
        {
            string candidate = scope?.Trim().ToLowerInvariant() ?? string.Empty;

            if (!KyberwareScopes.IsGrantable(candidate))
            {
                errors["scopes"] =
                [
                    "One of the scopes is not a scope a control-plane key may be issued with. The "
                    + "SDK ingestion scope belongs to a different credential type and is never "
                    + "grantable here.",
                ];

                break;
            }

            if (!caller.HasScope(candidate))
            {
                errors["scopes"] =
                [
                    "A key may not be issued with a scope the issuing credential does not itself "
                    + "hold.",
                ];

                break;
            }

            scopes.Add(candidate);
        }

        // A stored empty list means "governed by the role alone", which is every scope. A credential
        // that is itself limited to some scopes must not be able to issue that by naming none: the
        // new key then gets the issuer's own scopes, never more.
        if (scopes.Count == 0 && caller.Scopes.Count > 0 && !errors.ContainsKey("scopes"))
        {
            foreach (string held in caller.Scopes)
            {
                string inherited = held.Trim().ToLowerInvariant();

                if (KyberwareScopes.IsGrantable(inherited))
                {
                    scopes.Add(inherited);
                }
            }

            if (scopes.Count == 0)
            {
                errors["scopes"] =
                [
                    "The issuing credential holds no scope that a key may be issued with.",
                ];
            }
        }

        DateTimeOffset now = timeProvider.GetUtcNow();

        if (request.ExpiresAt is DateTimeOffset expiry && expiry <= now)
        {
            errors["expires_at"] = ["The expiry must be in the future."];
        }

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors, "The key cannot be issued as described.");
        }

        ApiKeyCredential credential = hasher.Create();

        ApiKey key = new()
        {
            TenantId = caller.TenantId,
            Name = name,
            Prefix = credential.Prefix,
            Hash = credential.Hash,
            Role = role,
            Scopes = scopes,

            // A request can have any offset, but the column takes only UTC.
            ExpiresAt = request.ExpiresAt?.ToUniversalTime(),
        };

        // The entry records the prefix, never the secret. The prefix is what an operator recognises
        // in a listing and what appears in logs; the secret exists only in the response body of this
        // one call.
        await audit.RecordAsync(
            token => keys.AddAsync(key, token),
            stored => AdministrativeAudit.Entry(
                caller,
                AuditActions.ApiKeyCreated,
                AuditActions.ApiKeySubject,
                stored.Id.ToString(),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["prefix"] = credential.Prefix,
                    ["role"] = role,
                    ["scopes"] = string.Join(',', scopes),
                }),
            cancellationToken);

        return TypedResults.Created(
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/api-keys/{key.Id}"),
            new ApiKeyCreatedResponse
            {
                Id = key.Id,
                Name = key.Name,
                Secret = credential.Token,
                Prefix = credential.Prefix,
                Role = key.Role,
                ExpiresAt = key.ExpiresAt,
            });
    }

    /// <summary>Revokes a key.</summary>
    /// <param name="id">The key identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="keys">Key storage.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="credentialCache">Drops any cached verification entry for the revoked key.</param>
    /// <param name="timeProvider">Clock used to stamp the revocation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204, 404, or 409 for the last active key that can manage API keys.</returns>
    /// <remarks>
    /// The row is kept so that audit entries referring to it keep referring to something that exists; it
    /// simply stops authenticating. A key cannot revoke itself while no other active key can manage API
    /// keys.
    /// </remarks>
    public static async Task<IResult> RevokeAsync(
        Guid id,
        HttpContext http,
        ApiKeyRepository keys,
        AuditLogWriter audit,
        KyberwareCredentialCache credentialCache,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(credentialCache);
        ArgumentNullException.ThrowIfNull(timeProvider);

        KyberwareCaller caller = http.RequireKyberwareCaller();
        DateTimeOffset now = timeProvider.GetUtcNow();

        // Without single sign-on there is no way back in once no key can issue the next one. The role and the
        // scope are what the KeysWrite policy asks for. The caller has just fulfilled it, so the rule stops a key
        // from revoking itself, and a different, leaked key only when the caller's own key was revoked or expired
        // in the meantime. An owner who signs in can always issue another key, so for them any key can go.
        (string Role, string Scope)? keyManager =
            string.Equals(caller.ActorType, KyberwareCaller.ApiKeyActor, StringComparison.Ordinal)
                ? (KyberwareRoles.Owner, KyberwareScopes.KeysWrite)
                : null;

        ApiKeyRevocation outcome = await audit.RecordAsync(
            token => keys.RevokeAsync(id, now, keyManager, token),
            result => result == ApiKeyRevocation.Revoked
                ? AdministrativeAudit.Entry(caller, AuditActions.ApiKeyRevoked, AuditActions.ApiKeySubject, id.ToString())
                : null,
            cancellationToken);

        if (outcome == ApiKeyRevocation.NotFound)
        {
            return KyberwareProblem.NotFound("There is no key with that identifier.");
        }

        if (outcome == ApiKeyRevocation.LastKeyManager)
        {
            return KyberwareProblem.Conflict(
                ProblemCodes.WriteConflict,
                "Cannot revoke the last active key that can manage API keys.",
                "Create another owner key first, without scopes or with the scope keys:write.");
        }

        await credentialCache.InvalidateKeyAsync(id, CancellationToken.None);

        return TypedResults.NoContent();
    }
}
