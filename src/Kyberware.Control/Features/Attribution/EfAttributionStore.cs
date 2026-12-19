using System.Collections.ObjectModel;
using System.Text.Json;

using Kyberware.Domain.Attribution;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Links;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Serialization;
using Kyberware.Persistence;
using Kyberware.Persistence.Repositories;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// The production <see cref="IAttributionStore"/>: EF Core for the control plane rows, the cached
/// link store for the one lookup that happens per reported open.
/// </summary>
/// <remarks>
/// The two integrity rules live in <see cref="AttributionRepository"/>, which owns the transaction
/// and the unique index violations that back them up. This class does not re-implement them; it
/// exists so the use cases can be exercised without a database and so that the link and claim code
/// reads sit behind the same seam as the writes.
/// </remarks>
public sealed partial class EfAttributionStore : IAttributionStore
{
    private const string DeletedTenantStatus = "deleted";

    private readonly KyberwareDbContext _db;
    private readonly AttributionRepository _attributions;
    private readonly ILinkStore _links;
    private readonly ILogger<EfAttributionStore> _logger;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="db">The control plane context.</param>
    /// <param name="attributions">Repository owning the attribution invariants.</param>
    /// <param name="links">Cached link lookup, used for reported opens.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public EfAttributionStore(
        KyberwareDbContext db,
        AttributionRepository attributions,
        ILinkStore links,
        ILogger<EfAttributionStore> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(attributions);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(logger);

        _db = db;
        _attributions = attributions;
        _links = links;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ConsentMode> GetTenantConsentModeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        string? mode = await _db.Tenants
            .AsNoTracking()
            .Where(t => t.Id == tenantId && t.Status != DeletedTenantStatus)
            .Select(t => t.ConsentMode)
            .FirstOrDefaultAsync(cancellationToken);

        return ParseConsentMode(mode);
    }

    /// <inheritdoc />
    public Task<Install> GetOrCreateInstallAsync(Install candidate, CancellationToken cancellationToken) =>
        _attributions.GetOrCreateInstallAsync(candidate, cancellationToken);

    /// <inheritdoc />
    public async Task RecordLoginKeyAsync(Guid installRowId, byte[] loginKeyHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loginKeyHash);

        Install? install = await _db.Installs
            .FirstOrDefaultAsync(i => i.Id == installRowId, cancellationToken);

        if (install is null || (install.LoginKeyHash is { } existing && existing.AsSpan().SequenceEqual(loginKeyHash)))
        {
            return;
        }

        install.LoginKeyHash = loginKeyHash;
        _ = await _db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task BackfillInstallAsync(
        Guid installRowId,
        string? platform,
        string? appVersion,
        string? rawReferrer,
        CancellationToken cancellationToken)
    {
        Install? install = await _db.Installs
            .FirstOrDefaultAsync(i => i.Id == installRowId, cancellationToken);

        if (install is null)
        {
            return;
        }

        bool changed = false;
        if ((string.IsNullOrWhiteSpace(install.Platform) || string.Equals(install.Platform, "unknown", StringComparison.Ordinal))
            && !string.IsNullOrWhiteSpace(platform)
            && !string.Equals(platform, "unknown", StringComparison.Ordinal))
        {
            install.Platform = platform;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(install.AppVersion) && !string.IsNullOrWhiteSpace(appVersion))
        {
            install.AppVersion = appVersion;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(install.RawReferrer) && !string.IsNullOrWhiteSpace(rawReferrer))
        {
            install.RawReferrer = rawReferrer;
            changed = true;
        }

        if (changed)
        {
            _ = await _db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public Task<AttributionRecord?> FindAttributionByInstallAsync(Guid installRowId, CancellationToken cancellationToken) =>
        _attributions.FindByInstallAsync(installRowId, cancellationToken);

    /// <inheritdoc />
    public Task<AttributionWriteResult> TryCreateAttributionAsync(AttributionRecord record, CancellationToken cancellationToken) =>
        _attributions.TryCreateAsync(record, cancellationToken);

    /// <inheritdoc />
    public async Task<AttributionWriteResult> TryUpgradeNoneAttributionAsync(
        AttributionRecord replacement,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacement);

        if (!_db.Database.IsRelational())
        {
            return await UpgradeNoneCoreAsync(replacement, useTransaction: false, cancellationToken);
        }

        Microsoft.EntityFrameworkCore.Storage.IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(
            token => UpgradeNoneCoreAsync(replacement, useTransaction: true, token),
            cancellationToken);
    }

    private async Task<AttributionWriteResult> UpgradeNoneCoreAsync(
        AttributionRecord replacement,
        bool useTransaction,
        CancellationToken cancellationToken)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = useTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        try
        {
            AttributionRecord? stored = await _db.Attributions
                .FirstOrDefaultAsync(a => a.InstallId == replacement.InstallId, cancellationToken);

            if (stored is null || !string.Equals(stored.MatchType, MatchTypeNames.None, StringComparison.Ordinal))
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                return new AttributionWriteResult(
                    stored is null ? AttributionOutcome.ClickAlreadyClaimed : AttributionOutcome.AlreadyAttributed,
                    stored);
            }

            if (replacement.ClickId is { Length: > 0 } clickId)
            {
                bool claimed = await _db.Attributions
                    .AnyAsync(a => a.ClickId == clickId && a.InstallId != replacement.InstallId, cancellationToken);

                if (claimed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    return new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null);
                }
            }

            stored.ClickId = replacement.ClickId;
            stored.LinkId = replacement.LinkId;
            stored.MatchType = replacement.MatchType;
            stored.Confidence = replacement.Confidence;
            stored.MatchedAt = replacement.MatchedAt;
            stored.WindowSeconds = replacement.WindowSeconds;
            stored.Evidence = replacement.Evidence;

            try
            {
                _ = await _db.SaveChangesAsync(cancellationToken);

                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return new AttributionWriteResult(AttributionOutcome.Created, stored);
            }
            catch (DbUpdateException exception) when (IsClickUniqueViolation(exception))
            {
                _db.Entry(stored).State = EntityState.Detached;

                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                return new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null);
            }
            catch (DbUpdateConcurrencyException)
            {
                _db.Entry(stored).State = EntityState.Detached;

                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                AttributionRecord? current = await _db.Attributions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(a => a.InstallId == replacement.InstallId, cancellationToken);

                return new AttributionWriteResult(
                    current is null ? AttributionOutcome.ClickAlreadyClaimed : AttributionOutcome.AlreadyAttributed,
                    current);
            }
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    /// <inheritdoc />
    public async Task<AttributionCommitResult> TryCreateAttributionAtomicAsync(
        AttributionRecord record,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (!_db.Database.IsRelational())
        {
            return await CreateAtomicCoreAsync(record, claimCode, eventType, now, buildOutboxPayloadJson, useTransaction: false, cancellationToken);
        }

        Microsoft.EntityFrameworkCore.Storage.IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            token => CreateAtomicCoreAsync(record, claimCode, eventType, now, buildOutboxPayloadJson, useTransaction: true, token),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<AttributionCommitResult> TryUpgradeNoneAttributionAtomicAsync(
        AttributionRecord replacement,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacement);

        if (!_db.Database.IsRelational())
        {
            return await UpgradeAtomicCoreAsync(replacement, claimCode, eventType, now, buildOutboxPayloadJson, useTransaction: false, cancellationToken);
        }

        Microsoft.EntityFrameworkCore.Storage.IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            token => UpgradeAtomicCoreAsync(replacement, claimCode, eventType, now, buildOutboxPayloadJson, useTransaction: true, token),
            cancellationToken);
    }

    private async Task<AttributionCommitResult> CreateAtomicCoreAsync(
        AttributionRecord record,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        bool useTransaction,
        CancellationToken cancellationToken)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = useTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        bool consumeClaimAfterRollback = false;
        try
        {
            AttributionRecord? forInstall = await _db.Attributions
                .FirstOrDefaultAsync(a => a.InstallId == record.InstallId, cancellationToken);

            if (forInstall is not null)
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                consumeClaimAfterRollback = claimCode is not null;
                return new AttributionCommitResult(
                    new AttributionWriteResult(AttributionOutcome.AlreadyAttributed, forInstall),
                    OutboxPersisted: false,
                    ClaimCodeConsumed: false);
            }

            if (record.ClickId is { Length: > 0 } clickId)
            {
                bool claimed = await _db.Attributions
                    .AnyAsync(a => a.ClickId == clickId, cancellationToken);

                if (claimed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    consumeClaimAfterRollback = claimCode is not null;
                    return new AttributionCommitResult(
                        new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null),
                        OutboxPersisted: false,
                        ClaimCodeConsumed: false);
                }
            }

            if (record.Id == Guid.Empty)
            {
                record.Id = Guid.CreateVersion7(now);
            }

            bool claimConsumed = false;
            if (claimCode is not null)
            {
                claimConsumed = await ConsumeClaimCodeInScopeAsync(claimCode.Id, now, useTransaction, cancellationToken);
                if (!claimConsumed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    return new AttributionCommitResult(
                        new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null),
                        OutboxPersisted: false,
                        ClaimCodeConsumed: true);
                }
            }

            _ = _db.Attributions.Add(record);

            bool outboxPersisted = false;
            if (buildOutboxPayloadJson is not null)
            {
                string payloadJson = buildOutboxPayloadJson(record);
                List<WebhookDelivery> deliveries = await WebhookRepository.PrepareDeliveriesAsync(
                    _db,
                    record.TenantId,
                    eventType,
                    payloadJson,
                    now,
                    cancellationToken);

                if (deliveries.Count > 0)
                {
                    _db.WebhookDeliveries.AddRange(deliveries);
                }

                outboxPersisted = true;
            }

            try
            {
                _ = await _db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return new AttributionCommitResult(
                    new AttributionWriteResult(AttributionOutcome.Created, record),
                    outboxPersisted,
                    claimConsumed);
            }
            catch (DbUpdateException exception) when (IsClickUniqueViolation(exception))
            {
                DetachPending(record);
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                consumeClaimAfterRollback = claimCode is not null;
                return new AttributionCommitResult(
                    new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null),
                    OutboxPersisted: false,
                    ClaimCodeConsumed: false);
            }
            catch (DbUpdateException exception) when (IsInstallUniqueViolation(exception))
            {
                DetachPending(record);
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                AttributionRecord existing = await _db.Attributions
                    .AsNoTracking()
                    .FirstAsync(a => a.InstallId == record.InstallId, cancellationToken);

                consumeClaimAfterRollback = claimCode is not null;
                return new AttributionCommitResult(
                    new AttributionWriteResult(AttributionOutcome.AlreadyAttributed, existing),
                    OutboxPersisted: false,
                    ClaimCodeConsumed: false);
            }
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }

            if (consumeClaimAfterRollback && claimCode is not null)
            {
                _ = await ConsumeClaimCodeAsync(claimCode.Id, now, cancellationToken);
            }
        }
    }

    private async Task<AttributionCommitResult> UpgradeAtomicCoreAsync(
        AttributionRecord replacement,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        bool useTransaction,
        CancellationToken cancellationToken)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = useTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        bool consumeClaimAfterRollback = false;
        try
        {
            AttributionRecord? stored = await _db.Attributions
                .FirstOrDefaultAsync(a => a.InstallId == replacement.InstallId, cancellationToken);

            if (stored is null || !string.Equals(stored.MatchType, MatchTypeNames.None, StringComparison.Ordinal))
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                consumeClaimAfterRollback = claimCode is not null && stored is not null;
                return new AttributionCommitResult(
                    new AttributionWriteResult(
                        stored is null ? AttributionOutcome.ClickAlreadyClaimed : AttributionOutcome.AlreadyAttributed,
                        stored),
                    OutboxPersisted: false,
                    ClaimCodeConsumed: false);
            }

            if (replacement.ClickId is { Length: > 0 } clickId)
            {
                bool claimed = await _db.Attributions
                    .AnyAsync(a => a.ClickId == clickId && a.InstallId != replacement.InstallId, cancellationToken);

                if (claimed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    consumeClaimAfterRollback = claimCode is not null;
                    return new AttributionCommitResult(
                        new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null),
                        OutboxPersisted: false,
                        ClaimCodeConsumed: false);
                }
            }

            bool claimConsumed = false;
            if (claimCode is not null)
            {
                claimConsumed = await ConsumeClaimCodeInScopeAsync(claimCode.Id, now, useTransaction, cancellationToken);
                if (!claimConsumed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    return new AttributionCommitResult(
                        new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null),
                        OutboxPersisted: false,
                        ClaimCodeConsumed: true);
                }
            }

            stored.ClickId = replacement.ClickId;
            stored.LinkId = replacement.LinkId;
            stored.MatchType = replacement.MatchType;
            stored.Confidence = replacement.Confidence;
            stored.MatchedAt = replacement.MatchedAt;
            stored.WindowSeconds = replacement.WindowSeconds;
            stored.Evidence = replacement.Evidence;

            bool outboxPersisted = false;
            if (buildOutboxPayloadJson is not null)
            {
                string payloadJson = buildOutboxPayloadJson(stored);
                List<WebhookDelivery> deliveries = await WebhookRepository.PrepareDeliveriesAsync(
                    _db,
                    stored.TenantId,
                    eventType,
                    payloadJson,
                    now,
                    cancellationToken);

                if (deliveries.Count > 0)
                {
                    _db.WebhookDeliveries.AddRange(deliveries);
                }

                outboxPersisted = true;
            }

            try
            {
                _ = await _db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return new AttributionCommitResult(
                    new AttributionWriteResult(AttributionOutcome.Created, stored),
                    outboxPersisted,
                    claimConsumed);
            }
            catch (DbUpdateException exception) when (IsClickUniqueViolation(exception))
            {
                _db.Entry(stored).State = EntityState.Detached;
                DetachPendingDeliveries();
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                consumeClaimAfterRollback = claimCode is not null;
                return new AttributionCommitResult(
                    new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null),
                    OutboxPersisted: false,
                    ClaimCodeConsumed: false);
            }
            catch (DbUpdateConcurrencyException)
            {
                _db.Entry(stored).State = EntityState.Detached;
                DetachPendingDeliveries();
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                AttributionRecord? current = await _db.Attributions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(a => a.InstallId == replacement.InstallId, cancellationToken);

                consumeClaimAfterRollback = claimCode is not null;
                return new AttributionCommitResult(
                    new AttributionWriteResult(
                        current is null ? AttributionOutcome.ClickAlreadyClaimed : AttributionOutcome.AlreadyAttributed,
                        current),
                    OutboxPersisted: false,
                    ClaimCodeConsumed: false);
            }
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }

            if (consumeClaimAfterRollback && claimCode is not null)
            {
                _ = await ConsumeClaimCodeAsync(claimCode.Id, now, cancellationToken);
            }
        }
    }

    private async Task<bool> ConsumeClaimCodeInScopeAsync(
        Guid claimCodeId,
        DateTimeOffset consumedAt,
        bool isRelational,
        CancellationToken cancellationToken)
    {
        if (isRelational)
        {
            return await ConsumeClaimCodeAsync(claimCodeId, consumedAt, cancellationToken);
        }

        ClaimCodeRecord? row = await _db.ClaimCodes
            .FirstOrDefaultAsync(c => c.Id == claimCodeId && c.ConsumedAt == null, cancellationToken);

        if (row is null)
        {
            return false;
        }

        row.ConsumedAt = consumedAt;
        return true;
    }

    private void DetachPending(AttributionRecord record)
    {
        _db.Entry(record).State = EntityState.Detached;
        DetachPendingDeliveries();
    }

    private void DetachPendingDeliveries()
    {
        foreach (Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<WebhookDelivery> entry in _db.ChangeTracker.Entries<WebhookDelivery>().Where(e => e.State == EntityState.Added).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private static bool IsClickUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is Npgsql.PostgresException postgres
        && string.Equals(postgres.SqlState, "23505", StringComparison.Ordinal)
        && string.Equals(postgres.ConstraintName, "uq_attributions_click", StringComparison.Ordinal);

    private static bool IsInstallUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is Npgsql.PostgresException postgres
        && string.Equals(postgres.SqlState, "23505", StringComparison.Ordinal)
        && string.Equals(postgres.ConstraintName, "uq_attributions_install", StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<ClaimCodeRecord?> FindClaimCodeAsync(byte[] codeHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(codeHash);

        return await _db.ClaimCodes
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.CodeHash == codeHash, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> ConsumeClaimCodeAsync(Guid claimCodeId, DateTimeOffset consumedAt, CancellationToken cancellationToken)
    {
        int changed = await _db.ClaimCodes
            .Where(c => c.Id == claimCodeId && c.ConsumedAt == null)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.ConsumedAt, consumedAt), cancellationToken);

        return changed == 1;
    }

    /// <inheritdoc />
    public async Task<ClaimCodeRecord> AddClaimCodeAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        _ = _db.ClaimCodes.Add(record);
        _ = await _db.SaveChangesAsync(cancellationToken);

        return record;
    }

    /// <inheritdoc />
    public async Task<bool> TryAddClaimCodeAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (record.Id == Guid.Empty)
        {
            record.Id = Guid.CreateVersion7();
        }

        if (!_db.Database.IsRelational())
        {
            ClaimCodeRecord? existing = await _db.ClaimCodes
                .FirstOrDefaultAsync(c => c.TenantId == record.TenantId && c.CodeHash == record.CodeHash, cancellationToken);

            if (existing is not null)
            {
                if (existing.ConsumedAt is null && existing.ExpiresAt > record.CreatedAt)
                {
                    return false;
                }

                existing.ClickId = record.ClickId;
                existing.LinkId = record.LinkId;
                existing.ExpiresAt = record.ExpiresAt;
                existing.CreatedAt = record.CreatedAt;
                existing.ConsumedAt = null;
            }
            else
            {
                _ = _db.ClaimCodes.Add(record);
            }

            _ = await _db.SaveChangesAsync(cancellationToken);
            return true;
        }

        const string insertSql = """
            INSERT INTO claim_codes (id, tenant_id, code_hash, click_id, link_id, expires_at, created_at)
            VALUES (@id, @tenant_id, @code_hash, @click_id, @link_id, @expires_at, @created_at)
            ON CONFLICT (tenant_id, code_hash) DO UPDATE
                SET click_id = EXCLUDED.click_id,
                    link_id = EXCLUDED.link_id,
                    expires_at = EXCLUDED.expires_at,
                    created_at = EXCLUDED.created_at,
                    consumed_at = NULL
              WHERE claim_codes.consumed_at IS NOT NULL
                 OR claim_codes.expires_at <= EXCLUDED.created_at
            """;

        int written = await _db.Database.ExecuteSqlRawAsync(
            insertSql,
            [
                new Npgsql.NpgsqlParameter("id", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = record.Id },
                new Npgsql.NpgsqlParameter("tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = record.TenantId },
                new Npgsql.NpgsqlParameter("code_hash", NpgsqlTypes.NpgsqlDbType.Bytea) { Value = record.CodeHash },
                new Npgsql.NpgsqlParameter("click_id", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)record.ClickId ?? DBNull.Value },
                new Npgsql.NpgsqlParameter("link_id", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)record.LinkId ?? DBNull.Value },
                new Npgsql.NpgsqlParameter("expires_at", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = record.ExpiresAt },
                new Npgsql.NpgsqlParameter("created_at", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = record.CreatedAt },
            ],
            cancellationToken);

        return written == 1;
    }

    /// <inheritdoc />
    public async Task<AttributedLink?> FindLinkAsync(long linkId, CancellationToken cancellationToken)
    {
        var row = await _db.Links
            .AsNoTracking()
            .Where(l => l.Id == linkId)
            .Select(l => new
            {
                l.Id,
                l.TenantId,
                l.DeeplinkPath,
                l.Title,
                l.Utm,
                l.RoutingRules,
                Campaign = _db.Campaigns
                    .Where(c => c.Id == l.CampaignId)
                    .Select(c => c.Name)
                    .FirstOrDefault(),
                DomainConsentMode = _db.Domains
                    .Where(d => d.Id == l.DomainId)
                    .Select(d => d.ConsentModeOverride)
                    .FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new AttributedLink(
                row.Id,
                row.TenantId,
                row.DeeplinkPath,
                row.Campaign,
                row.Title,
                ReadParameters(row.Utm),
                ReadRoutingRules(row.RoutingRules),
                DomainConsentMode: ParseNullableConsentMode(row.DomainConsentMode));
    }

    /// <inheritdoc />
    public async Task<ConsentMode?> GetStrictestDomainConsentModeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        List<string> overrides = await _db.Domains
            .AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.ConsentModeOverride != null)
            .Select(d => d.ConsentModeOverride!)
            .Distinct()
            .ToListAsync(cancellationToken);

        return overrides.Count == 0
            ? null
            : overrides.Select(ParseConsentMode).Min();
    }

    /// <inheritdoc />
    public async Task<AttributedLink?> FindLinkByHostAndSlugAsync(string host, string slug, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        LinkSnapshot? snapshot = await _links.FindAsync(host, slug, cancellationToken);

        if (snapshot is null)
        {
            return null;
        }

        string? campaign = snapshot.CampaignId is { } campaignId
            ? await _db.Campaigns
                .AsNoTracking()
                .Where(c => c.Id == campaignId)
                .Select(c => c.Name)
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        return new AttributedLink(
            snapshot.Id,
            snapshot.TenantId,
            snapshot.DeeplinkPath,
            campaign,
            snapshot.Title,
            snapshot.Utm,
            snapshot.RoutingRules,
            snapshot.IsServable(DateTimeOffset.UtcNow),
            snapshot.DomainConsentMode);
    }

    private static Kyberware.Domain.Routing.RoutingRule[] ReadRoutingRules(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize(json, KyberwareDomainJsonContext.Default.RoutingRuleArray) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Maps an optional stored domain consent override onto the enumeration, failing closed.</summary>
    private static ConsentMode? ParseNullableConsentMode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : ParseConsentMode(value);

    /// <summary>Maps the stored consent mode text onto the enumeration, failing closed.</summary>
    private static ConsentMode ParseConsentMode(string? value) => value switch
    {
        "full" => ConsentMode.Full,
        "aggregate_only" => ConsentMode.AggregateOnly,
        _ => ConsentMode.Off,
    };

    /// <summary>
    /// Decodes the UTM document of a link. A document that is not a flat string map degrades to no
    /// parameters rather than failing the attribution; the match is still correct, only poorer.
    /// </summary>
    private ReadOnlyDictionary<string, string> ReadParameters(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        try
        {
            Dictionary<string, string>? values =
                JsonSerializer.Deserialize(json, KyberwareDomainJsonContext.Default.DictionaryStringString);

            return values is null || values.Count == 0
                ? ReadOnlyDictionary<string, string>.Empty
                : new ReadOnlyDictionary<string, string>(values);
        }
        catch (JsonException exception)
        {
            LogMalformedUtm(_logger, exception);
            return ReadOnlyDictionary<string, string>.Empty;
        }
    }

    [LoggerMessage(
        EventId = 5201,
        Level = LogLevel.Warning,
        Message = "A links.utm document is not a flat string map and was ignored.")]
    private static partial void LogMalformedUtm(ILogger logger, Exception exception);
}
