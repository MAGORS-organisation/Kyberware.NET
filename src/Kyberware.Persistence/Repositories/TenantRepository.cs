namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes tenants.
/// </summary>
/// <remarks>
/// Tenants are the one table where the tenant filter has to be stepped over regularly: provisioning
/// a tenant happens before there is a tenant, and authentication has to find one from a slug before
/// it can establish one. Every such method opens a <see cref="CrossTenantScope"/> with a stated
/// reason and drops only the tenant filter by name, so the step over is visible in the code rather
/// than implied by an <c>IgnoreQueryFilters()</c> somewhere.
/// </remarks>
public sealed class TenantRepository : ITenantLookup
{
    /// <summary>The order of the tenants: by identifier, which is the order of their creation.</summary>
    public static readonly PageOrder<Tenant> Order = PageOrder.Ascending("tenants", (Tenant t) => t.Id);

    private readonly KyberwareDbContext _db;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The control-plane context.</param>
    public TenantRepository(KyberwareDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
    }

    /// <summary>Loads the tenant in scope.</summary>
    /// <param name="id">The tenant identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenant, or <see langword="null"/> when it does not exist, is deleted, or
    /// belongs to somebody else — the three are deliberately indistinguishable.</returns>
    public async Task<Tenant?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        return await _db.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    /// <summary>Finds a tenant by its identifier, before authentication has established one.</summary>
    /// <param name="id">The tenant identifier, as carried by an identity-provider token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenant, or <see langword="null"/>.</returns>
    public async Task<Tenant?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "resolving a tenant from its identifier during sign in, before a tenant is in scope");

        return await _db.Tenants
            .AsNoTracking()
            .AcrossTenants()
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    /// <summary>Finds a tenant by its slug, before authentication has established one.</summary>
    /// <param name="slug">The tenant slug, matched case insensitively by the citext column.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenant, or <see langword="null"/>.</returns>
    public async Task<Tenant?> FindBySlugAsync(string slug, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "resolving a tenant from its slug during sign in, before a tenant is in scope");

        return await _db.Tenants
            .AsNoTracking()
            .AcrossTenants()
            .FirstOrDefaultAsync(t => t.Slug == slug, cancellationToken);
    }

    /// <summary>Lists tenants for the instance operator.</summary>
    /// <param name="includeDeleted">Whether to include tenants marked deleted.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenants, oldest first, which for UUIDv7 keys is creation order.</returns>
    public async Task<PagedResponse<Tenant>> ListAsync(
        bool includeDeleted,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "instance administration lists every tenant");

        IQueryable<Tenant> query = _db.Tenants.AsNoTracking().AcrossTenants();

        if (includeDeleted)
        {
            query = query.IncludeSoftDeleted();
        }

        return await query.ToPageAsync(Order, page, cancellationToken);
    }

    /// <summary>Counts provisioned tenants across the instance.</summary>
    /// <param name="includeDeleted">Whether to include tenants marked deleted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenant count.</returns>
    public async Task<int> CountAsync(bool includeDeleted, CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "checking single-tenant self-service provisioning limits");

        IQueryable<Tenant> query = _db.Tenants.AsNoTracking().AcrossTenants();

        if (includeDeleted)
        {
            query = query.IncludeSoftDeleted();
        }

        return await query.CountAsync(cancellationToken);
    }

    /// <summary>Provisions a tenant.</summary>
    /// <param name="tenant">The tenant to create. Its identifier may be left empty.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created tenant, with its identifier and creation instant filled in.</returns>
    public async Task<Tenant> CreateAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "provisioning a tenant happens before that tenant can be in scope");

        _db.Tenants.Add(tenant);
        await _db.SaveChangesAsync(cancellationToken);
        return tenant;
    }

    /// <summary>Changes the tenant in scope, as it is stored at this moment.</summary>
    /// <param name="change">Changes the tenant. It runs again when the transaction is repeated.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The changed tenant, or <see langword="null"/> when it is deleted.</returns>
    /// <remarks>
    /// The row stays locked until the end of the transaction, so a second change waits and then finds the values that
    /// it really replaces. New links and keys of the tenant refer to this row and do not wait: a
    /// <c>FOR NO KEY UPDATE</c> lock lets them pass.
    /// </remarks>
    public Task<Tenant?> ChangeOwnAsync(Action<Tenant> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        return _db.InTransactionAsync(
            async token =>
            {
                Tenant? tenant = await _db.Tenants
                    .FromSql($"SELECT * FROM tenants WHERE id = {_db.TenantFilterValue} FOR NO KEY UPDATE")
                    .FirstOrDefaultAsync(token);

                if (tenant is null)
                {
                    return null;
                }

                change(tenant);
                await _db.SaveChangesAsync(token);

                return tenant;
            },
            cancellationToken);
    }

    /// <summary>Marks a tenant deleted without removing its rows.</summary>
    /// <param name="id">The tenant identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a row was updated.</returns>
    /// <remarks>
    /// A hard delete would cascade through links, keys and the audit trail, and the audit trail is
    /// the one thing that has to outlive the objects it describes. The row stays; the soft delete
    /// filter stops it appearing anywhere it should not.
    /// </remarks>
    public async Task<bool> SoftDeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "instance administration deactivates a tenant");

        Tenant? tenant = await _db.Tenants
            .AcrossTenants()
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

        if (tenant is null)
        {
            return false;
        }

        tenant.Status = "deleted";
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Lists normalised domain hosts owned by <paramref name="tenantId"/> across tenant scopes.</summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenant's domain hosts.</returns>
    public async Task<IReadOnlyList<string>> ListDomainHostsAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "listing a tenant's domain hosts so edge caches can be invalidated alongside tenant changes");

        return await _db.Domains
            .AsNoTracking()
            .AcrossTenants()
            .Where(d => d.TenantId == tenantId)
            .Select(d => d.Host)
            .ToListAsync(cancellationToken);
    }
}
