namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes control-plane API keys.
/// </summary>
/// <remarks>
/// Authentication happens before a tenant is in scope — the key is what establishes it — so the
/// lookup by prefix is one of the few genuinely cross-tenant reads in the control plane. It is
/// written as such, explicitly, rather than by leaving the tenant filter off everything.
/// </remarks>
public sealed class ApiKeyRepository
{
    /// <summary>The order of the API keys: newest first.</summary>
    public static readonly PageOrder<ApiKey> Order = PageOrder.Descending("api-keys", (ApiKey k) => k.CreatedAt, k => k.Id);

    private readonly KyberwareDbContext _db;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The control-plane context.</param>
    public ApiKeyRepository(KyberwareDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
    }

    /// <summary>
    /// Finds the key with a given public prefix, for authentication.
    /// </summary>
    /// <param name="prefix">The public prefix presented by the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The key, or <see langword="null"/> when there is none or it has been revoked.</returns>
    /// <remarks>
    /// The returned row carries the Argon2id hash, which the caller compares with
    /// <c>CryptographicOperations.FixedTimeEquals</c> and never with equality.
    /// A revoked key is filtered out here rather than checked afterwards, so forgetting the check
    /// is not possible; expiry is left to the caller because an expired key deserves a different
    /// answer from an unknown one.
    /// </remarks>
    public async Task<ApiKey?> FindByPrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "an API key is what establishes the tenant, so it cannot be looked up within one");

        return await _db.ApiKeys
            .AsNoTracking()
            .AcrossTenants()
            .FirstOrDefaultAsync(k => k.Prefix == prefix, cancellationToken);
    }

    /// <summary>Lists the keys of the tenant in scope.</summary>
    /// <param name="includeRevoked">Whether revoked keys are listed too.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys, newest first.</returns>
    public Task<PagedResponse<ApiKey>> ListAsync(
        bool includeRevoked,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        IQueryable<ApiKey> query = _db.ApiKeys.AsNoTracking();

        if (includeRevoked)
        {
            query = query.IncludeSoftDeleted();
        }

        return query.ToPageAsync(Order, page, cancellationToken);
    }

    /// <summary>Issues a key for the tenant in scope.</summary>
    /// <param name="key">The key row, carrying the prefix and the hash of the secret.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored key.</returns>
    public async Task<ApiKey> AddAsync(ApiKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);

        _db.ApiKeys.Add(key);
        await _db.SaveChangesAsync(cancellationToken);
        return key;
    }

    /// <summary>Revokes a key of the tenant in scope.</summary>
    /// <param name="id">The key identifier.</param>
    /// <param name="revokedAt">Instant of revocation.</param>
    /// <param name="keyManager">
    /// The role and the scope that let a key manage the tenant's keys, when the last active key with both
    /// has to stay, or <see langword="null"/> when any key can go. A key without scopes has all of them.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened to the key.</returns>
    /// <remarks>
    /// <para>
    /// The row is kept so that the audit entries referring to it keep referring to something that
    /// exists; the soft delete filter is what stops it authenticating anything again.
    /// </para>
    /// <para>
    /// The active keys that can manage keys are locked until the end of the transaction. Two of them that
    /// are revoked at the same moment would otherwise each count the other as the one that stays. All
    /// of them are locked, always in the same order, so that two revocations never hold a key the
    /// other one waits for. The key itself is locked too, so that only one of two calls revokes it.
    /// </para>
    /// </remarks>
    public Task<ApiKeyRevocation> RevokeAsync(
        Guid id,
        DateTimeOffset revokedAt,
        (string Role, string Scope)? keyManager,
        CancellationToken cancellationToken) =>
        _db.InTransactionAsync(
            async token =>
            {
                if (keyManager is var (role, scope))
                {
                    List<Guid> managers = await _db.ApiKeys
                        .FromSql(
                            $"""
                             SELECT * FROM api_keys
                             WHERE tenant_id = {_db.TenantFilterValue}
                               AND role = {role}
                               AND (cardinality(scopes) = 0 OR {scope} = ANY (scopes))
                               AND revoked_at IS NULL
                               AND (expires_at IS NULL OR expires_at > {revokedAt})
                             ORDER BY id
                             FOR UPDATE
                             """)
                        .Select(k => k.Id)
                        .ToListAsync(token);

                    if (managers is [Guid last] && last == id)
                    {
                        return ApiKeyRevocation.LastKeyManager;
                    }
                }

                ApiKey? key = await _db.ApiKeys
                    .FromSql($"SELECT * FROM api_keys WHERE tenant_id = {_db.TenantFilterValue} AND id = {id} FOR UPDATE")
                    .FirstOrDefaultAsync(token);

                if (key is null)
                {
                    return ApiKeyRevocation.NotFound;
                }

                key.RevokedAt = revokedAt;
                await _db.SaveChangesAsync(token);

                return ApiKeyRevocation.Revoked;
            },
            cancellationToken);

    /// <summary>
    /// Records that a key was used, without loading it.
    /// </summary>
    /// <param name="id">The key identifier.</param>
    /// <param name="usedAt">Instant of use.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows written.</returns>
    /// <remarks>
    /// This runs on every authenticated request, so it is an <c>ExecuteUpdate</c> rather than a load
    /// and a save: one statement, no materialization, no change tracking. The query filters still
    /// apply — <c>ExecuteUpdate</c> composes over the filtered queryable — so the tenant scoping is
    /// not lost by stepping around <c>SaveChanges</c>.
    /// </remarks>
    public async Task<int> TouchLastUsedAsync(
        Guid id,
        DateTimeOffset usedAt,
        CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "the key is touched during authentication, before the tenant it identifies is in scope");

        return await _db.ApiKeys
            .AcrossTenants()
            .Where(k => k.Id == id)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(k => k.LastUsedAt, usedAt),
                cancellationToken);
    }
}
