using Kyberware.Domain.Ports;

using Microsoft.EntityFrameworkCore;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Erases an installation's attributable records within a single tenant for GDPR Article 17 / DSAR
/// compliance.
/// </summary>
public sealed class PrivacyErasureStore : IPrivacyErasureStore
{
    private readonly KyberwareDbContext _db;

    /// <summary>Creates the erasure store.</summary>
    /// <param name="db">The control-plane database context.</param>
    public PrivacyErasureStore(KyberwareDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
    }

    /// <inheritdoc />
    public async Task<InstallErasureResult> EraseInstallAsync(
        Guid tenantId,
        string installId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installId);

        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant identifier is required.", nameof(tenantId));
        }

        return _db.Database.IsRelational()
            ? await _db.InTransactionAsync(token => ExecuteCoreAsync(tenantId, installId, token), cancellationToken)
            : await ExecuteCoreAsync(tenantId, installId, cancellationToken);
    }

    private async Task<InstallErasureResult> ExecuteCoreAsync(
        Guid tenantId,
        string installId,
        CancellationToken cancellationToken)
    {
        List<Guid> installRowIds = await _db.Installs
            .AsNoTracking()
            .Where(i => i.TenantId == tenantId && i.InstallId == installId)
            .Select(i => i.Id)
            .ToListAsync(cancellationToken);

        int erasedAttributions = 0;
        int erasedInstalls = 0;

        if (installRowIds.Count > 0)
        {
            erasedAttributions = await _db.Attributions
                .Where(a => a.TenantId == tenantId && installRowIds.Contains(a.InstallId))
                .ExecuteDeleteAsync(cancellationToken);

            erasedInstalls = await _db.Installs
                .Where(i => i.TenantId == tenantId && installRowIds.Contains(i.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        int erasedSdkEvents = _db.Database.IsRelational()
            ? await _db.Database.ExecuteSqlAsync(
                $"DELETE FROM sdk_events WHERE tenant_id = {tenantId} AND install_id = {installId}",
                cancellationToken)
            : 0;

        if (_db.Database.IsRelational())
        {
            // Scrub install_id from queued/historical webhook delivery payloads while keeping
            // delivery metadata intact for operational auditing.
            _ = await _db.Database.ExecuteSqlAsync(
                $$"""
                UPDATE webhook_deliveries
                SET payload = jsonb_set(payload, '{data,install_id}', '"[erased]"'::jsonb, false)
                WHERE tenant_id = {{tenantId}}
                  AND payload->'data'->>'install_id' = {{installId}}
                """,
                cancellationToken);
        }

        return new InstallErasureResult(erasedInstalls, erasedAttributions, erasedSdkEvents);
    }
}
