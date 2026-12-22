using Kyberware.Domain.Attribution;

using Npgsql;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes installations and the attributions that tie them to clicks.
/// </summary>
public sealed class AttributionRepository
{
    /// <summary>PostgreSQL SQLSTATE for a unique violation.</summary>
    private const string UniqueViolation = "23505";

    /// <summary>Name of the index that enforces one attribution per installation.</summary>
    private const string InstallUniqueIndex = "uq_attributions_install";

    /// <summary>Name of the partial index that enforces one installation per click.</summary>
    private const string ClickUniqueIndex = "uq_attributions_click";

    private readonly KyberwareDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The control-plane context.</param>
    /// <param name="timeProvider">Clock used to stamp installations and matches.</param>
    public AttributionRepository(KyberwareDbContext db, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _db = db;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Returns the installation row for an SDK install identifier, creating it on first sight.
    /// </summary>
    /// <param name="candidate">The installation as reported by the SDK.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored installation.</returns>
    /// <remarks>
    /// The unique index on <c>(app_id, install_id)</c> is what makes a repeated resolve idempotent,
    /// and the race between two concurrent first opens is resolved by catching its violation rather
    /// than by locking: the loser simply reads the row the winner wrote.
    /// </remarks>
    public async Task<Install> GetOrCreateInstallAsync(
        Install candidate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        Install? existing = await _db.Installs
            .FirstOrDefaultAsync(
                i => i.AppId == candidate.AppId && i.InstallId == candidate.InstallId,
                cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        if (candidate.FirstOpenAt == default)
        {
            candidate.FirstOpenAt = _timeProvider.GetUtcNow();
        }

        _db.Installs.Add(candidate);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return candidate;
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, indexName: null))
        {
            _db.Entry(candidate).State = EntityState.Detached;

            return await _db.Installs
                .FirstAsync(
                    i => i.AppId == candidate.AppId && i.InstallId == candidate.InstallId,
                    cancellationToken);
        }
    }

    /// <summary>Reads the attribution of an installation.</summary>
    /// <param name="installRowId">Primary key of the installation row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The attribution, or <see langword="null"/>.</returns>
    public async Task<AttributionRecord?> FindByInstallAsync(
        Guid installRowId,
        CancellationToken cancellationToken)
    {
        return await _db.Attributions
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.InstallId == installRowId, cancellationToken);
    }

    /// <summary>Reads the attribution that claimed a click.</summary>
    /// <param name="clickId">The public click identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The attribution, or <see langword="null"/> when the click is unclaimed.</returns>
    public async Task<AttributionRecord?> FindByClickIdAsync(
        string clickId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clickId);

        return await _db.Attributions
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.ClickId == clickId, cancellationToken);
    }

    /// <summary>
    /// Writes an attribution, honouring both of its uniqueness rules.
    /// </summary>
    /// <param name="record">The attribution to write.</param>
    /// <param name="announce">Renders the event for the attribution as it will be stored, or
    /// <see langword="null"/> to announce nothing.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened, and the attribution now in force.</returns>
    /// <remarks>
    /// <para>
    /// Two invariants hold here and neither is left to application discipline. One installation has
    /// at most one attribution, and one click is credited to at most one installation.
    /// Both are unique indexes; this method checks first so the ordinary case gets a clear answer
    /// rather than an exception, and catches the violation so the racing case gets the same answer
    /// instead of a 500.
    /// </para>
    /// <para>
    /// A foreign key from <c>attributions.click_id</c> to <c>click_events</c> is impossible — the
    /// click stream is partitioned with a composite primary key, so there is nothing unique on
    /// <c>click_id</c> alone to reference — which is exactly why the partial unique index and this
    /// check exist.
    /// </para>
    /// <para>
    /// The write joins the transaction of its caller. EF Core takes a savepoint before it saves and
    /// returns to it when an index refuses the row, so what the caller wrote earlier in the
    /// transaction stays, and the caller can still commit it.
    /// </para>
    /// </remarks>
    public async Task<AttributionWriteResult> TryCreateAsync(
        AttributionRecord record,
        Func<AttributionRecord, OutboxEvent>? announce,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (record.MatchedAt == default)
        {
            record.MatchedAt = now;
        }

        if (record.Id == Guid.Empty)
        {
            // The event names the attribution, so the identifier has to exist before the insert.
            record.Id = Guid.CreateVersion7(now);
        }

        AttributionRecord? forInstall = await FindByInstallAsync(record.InstallId, cancellationToken);

        if (forInstall is not null)
        {
            return new AttributionWriteResult(AttributionOutcome.AlreadyAttributed, forInstall);
        }

        if (await IsClaimedAsync(record.ClickId, cancellationToken))
        {
            return new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null);
        }

        _db.Attributions.Add(record);

        return await SaveAsync(record, announce, now, cancellationToken);
    }

    /// <summary>
    /// Replaces a stored <c>none</c> decision with a match, in place.
    /// </summary>
    /// <param name="replacement">The match. Its <see cref="AttributionRecord.InstallId"/> names the
    /// row to replace.</param>
    /// <param name="announce">Renders the event for the attribution as it will be stored, or
    /// <see langword="null"/> to announce nothing.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="AttributionOutcome.Created"/> when the row was replaced,
    /// <see cref="AttributionOutcome.AlreadyAttributed"/> when the installation already carries a
    /// match and must keep it, and <see cref="AttributionOutcome.ClickAlreadyClaimed"/> when the
    /// click is spoken for or the installation no longer has a decision to replace.
    /// </returns>
    /// <remarks>
    /// The write joins the transaction of its caller, on the terms described on
    /// <see cref="TryCreateAsync"/>. The row stays locked until that transaction ends, so two calls
    /// that replace the same <c>none</c> take turns: the second one waits, reads the match the first
    /// one stored, and keeps it.
    /// </remarks>
    public async Task<AttributionWriteResult> TryReplaceNoneAsync(
        AttributionRecord replacement,
        Func<AttributionRecord, OutboxEvent>? announce,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacement);

        AttributionRecord? stored = await _db.Attributions
            .FromSql(
                $"""
                 SELECT * FROM attributions
                 WHERE tenant_id = {replacement.TenantId} AND install_id = {replacement.InstallId}
                 FOR UPDATE
                 """)
            .FirstOrDefaultAsync(cancellationToken);

        if (stored is not null && !string.Equals(stored.MatchType, MatchTypeNames.None, StringComparison.Ordinal))
        {
            return new AttributionWriteResult(AttributionOutcome.AlreadyAttributed, stored);
        }

        if (stored is null || await IsClaimedAsync(replacement.ClickId, cancellationToken))
        {
            return new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null);
        }

        stored.ClickId = replacement.ClickId;
        stored.LinkId = replacement.LinkId;
        stored.MatchType = replacement.MatchType;
        stored.Confidence = replacement.Confidence;
        stored.MatchedAt = replacement.MatchedAt;
        stored.WindowSeconds = replacement.WindowSeconds;
        stored.Evidence = replacement.Evidence;

        return await SaveAsync(stored, announce, _timeProvider.GetUtcNow(), cancellationToken);
    }

    /// <summary>Whether an attribution already claimed the click.</summary>
    /// <param name="clickId">The click, or <see langword="null"/> for a decision that names none.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the click is spoken for.</returns>
    private async Task<bool> IsClaimedAsync(string? clickId, CancellationToken cancellationToken) =>
        !string.IsNullOrEmpty(clickId)
        && await _db.Attributions.AnyAsync(a => a.ClickId == clickId, cancellationToken);

    /// <summary>
    /// Saves a pending attribution with the outbox rows that announce it, and translates a race the
    /// unique indexes decided.
    /// </summary>
    /// <param name="record">The attribution, already tracked with the values to store.</param>
    /// <param name="announce">Renders the event, or <see langword="null"/> to announce nothing.</param>
    /// <param name="now">The instant of the write.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened, and the attribution now in force.</returns>
    private async Task<AttributionWriteResult> SaveAsync(
        AttributionRecord record,
        Func<AttributionRecord, OutboxEvent>? announce,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        List<WebhookDelivery> deliveries = [];

        if (announce is not null)
        {
            OutboxEvent announcement = announce(record);

            deliveries = await WebhookRepository.PrepareDeliveriesAsync(
                _db,
                record.TenantId,
                announcement.EventType,
                announcement.PayloadJson,
                now,
                cancellationToken);
        }

        _db.WebhookDeliveries.AddRange(deliveries);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return new AttributionWriteResult(AttributionOutcome.Created, record);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, ClickUniqueIndex))
        {
            // Another installation claimed the same click between the check and the write. The
            // index is what actually decided it; this branch only translates the decision.
            Detach(record, deliveries);
            return new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, InstallUniqueIndex))
        {
            Detach(record, deliveries);

            AttributionRecord existing = await _db.Attributions
                .AsNoTracking()
                .FirstAsync(a => a.InstallId == record.InstallId, cancellationToken);

            return new AttributionWriteResult(AttributionOutcome.AlreadyAttributed, existing);
        }
    }

    /// <summary>
    /// Takes refused rows back out of the change tracker, where the next save of the same
    /// transaction would try them again.
    /// </summary>
    /// <param name="record">The refused attribution.</param>
    /// <param name="deliveries">The outbox rows that would have announced it.</param>
    private void Detach(AttributionRecord record, List<WebhookDelivery> deliveries)
    {
        _db.Entry(record).State = EntityState.Detached;

        foreach (WebhookDelivery delivery in deliveries)
        {
            _db.Entry(delivery).State = EntityState.Detached;
        }
    }

    /// <summary>Tells a unique index violation from any other write failure.</summary>
    /// <param name="exception">The failure reported by EF Core.</param>
    /// <param name="indexName">The index that must have been violated, or
    /// <see langword="null"/> to accept any.</param>
    /// <returns><see langword="true"/> when the failure is that unique violation.</returns>
    private static bool IsUniqueViolation(DbUpdateException exception, string? indexName)
    {
        if (exception.InnerException is not PostgresException postgres
            || !string.Equals(postgres.SqlState, UniqueViolation, StringComparison.Ordinal))
        {
            return false;
        }

        return indexName is null
            || string.Equals(postgres.ConstraintName, indexName, StringComparison.Ordinal);
    }
}
