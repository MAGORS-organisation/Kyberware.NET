using Microsoft.EntityFrameworkCore;

namespace Kyberware.Control.Features.Tenants;

/// <summary>
/// Reads and writes tenants other than the one in scope.
/// </summary>
/// <remarks>
/// <para>
/// Tenant administration is the one control-plane operation that legitimately crosses tenants:
/// provisioning happens before the tenant exists, and an instance operator edits tenants that are
/// not the one their own credential established. Every method here therefore opens a
/// <see cref="CrossTenantScope"/> with a written reason and drops the tenant filter by name — the
/// sanctioned form of that step, and the only one that is greppable.
/// </para>
/// <para>
/// Who may call this is settled before it: <c>KyberwarePolicies.TenantsWrite</c> requires the caller to be
/// recognised as the instance operator, either because their tenant is named in
/// <c>Kyberware:Control:InstanceTenantId</c> or because <c>Kyberware:Control:AllowTenantSelfService</c> is on.
/// With neither set the policy denies every caller, which is the right posture for a deployment that
/// has not decided.
/// </para>
/// </remarks>
public sealed class TenantAdministration
{
    private readonly KyberwareDbContext _db;

    /// <summary>Creates the service.</summary>
    /// <param name="db">The control-plane context.</param>
    public TenantAdministration(KyberwareDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
    }

    /// <summary>Loads any tenant by identifier.</summary>
    /// <param name="id">The tenant identifier.</param>
    /// <param name="includeDeleted">Whether a deactivated tenant is returned too.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenant, or <see langword="null"/>.</returns>
    public async Task<Tenant?> GetAsync(
        Guid id,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "instance administration reads a tenant that is not the caller's own");

        IQueryable<Tenant> query = _db.Tenants.AsNoTracking().AcrossTenants();

        if (includeDeleted)
        {
            query = query.IncludeSoftDeleted();
        }

        return await query.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    /// <summary>Changes any tenant, as it is stored at this moment.</summary>
    /// <param name="id">The tenant identifier.</param>
    /// <param name="change">Changes the tenant. It runs again when the transaction is repeated.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The changed tenant, or <see langword="null"/> when there is no such tenant.</returns>
    /// <remarks>
    /// The row is locked as in <see cref="TenantRepository.ChangeOwnAsync"/>, because the operator and the owner of
    /// the tenant can change it at the same time.
    /// </remarks>
    public async Task<Tenant?> ChangeAsync(Guid id, Action<Tenant> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "instance administration edits a tenant that is not the caller's own");

        return await _db.InTransactionAsync(
            async token =>
            {
                Tenant? tenant = await _db.Tenants
                    .FromSql($"SELECT * FROM tenants WHERE id = {id} FOR NO KEY UPDATE")
                    .AcrossTenants()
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

    /// <summary>Reports whether a slug is already taken.</summary>
    /// <param name="slug">The candidate slug.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a tenant already uses it.</returns>
    /// <remarks>
    /// Deactivated tenants are included. Their audit entries still refer to the slug, and handing it
    /// to somebody else would make an old entry read as though it described the new tenant.
    /// </remarks>
    public async Task<bool> SlugExistsAsync(string slug, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "a tenant slug is unique across the instance, so the check has to span tenants");

        return await _db.Tenants
            .AsNoTracking()
            .AcrossTenants()
            .IncludeSoftDeleted()
            .AnyAsync(t => t.Slug == slug, cancellationToken);
    }
}
