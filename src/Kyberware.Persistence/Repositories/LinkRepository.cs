using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Primitives;
using Kyberware.Persistence.Internal;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes links, their revision history and the snapshot the edge caches.
/// </summary>
public sealed class LinkRepository
{
    private readonly KyberwareDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The control-plane context.</param>
    /// <param name="timeProvider">Clock used to stamp revisions.</param>
    public LinkRepository(KyberwareDbContext db, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _db = db;
        _timeProvider = timeProvider;
    }

    /// <summary>Loads one link of the tenant in scope.</summary>
    /// <param name="id">The link identifier.</param>
    /// <param name="includeQuarantined">Whether a withdrawn link is returned too.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The link, or <see langword="null"/>.</returns>
    public async Task<Link?> GetAsync(
        long id,
        bool includeQuarantined,
        CancellationToken cancellationToken)
    {
        IQueryable<Link> query = _db.Links.AsNoTracking();

        if (includeQuarantined)
        {
            query = query.IncludeSoftDeleted();
        }

        return await query.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
    }

    /// <summary>Finds a link of the tenant in scope by domain and slug.</summary>
    /// <param name="domainId">The domain.</param>
    /// <param name="slug">The slug, normalized before the lookup.</param>
    /// <param name="includeQuarantined">Whether a withdrawn link is returned too.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The link, or <see langword="null"/>.</returns>
    public async Task<Link?> FindBySlugAsync(
        Guid domainId,
        string slug,
        bool includeQuarantined,
        CancellationToken cancellationToken)
    {
        if (!SlugPolicy.TryNormalize(slug, out string normalized))
        {
            return null;
        }

        IQueryable<Link> query = _db.Links.AsNoTracking();

        if (includeQuarantined)
        {
            query = query.IncludeSoftDeleted();
        }

        return await query.FirstOrDefaultAsync(
            l => l.DomainId == domainId && l.Slug == normalized,
            cancellationToken);
    }

    /// <summary>
    /// Reports whether a slug is already taken on a domain, so a create can answer
    /// <see cref="ProblemCodes.SlugTaken"/> instead of failing on the unique index.
    /// </summary>
    /// <param name="domainId">The domain.</param>
    /// <param name="slug">The slug, normalized before the lookup.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the slug exists on that domain.</returns>
    /// <remarks>
    /// The check deliberately includes quarantined links: a withdrawn slug is not free for reuse,
    /// because the old short URL is still in circulation and handing it to somebody else would turn
    /// a 410 into a redirect to unrelated content.
    /// </remarks>
    public async Task<bool> SlugExistsAsync(
        Guid domainId,
        string slug,
        CancellationToken cancellationToken)
    {
        if (!SlugPolicy.TryNormalize(slug, out string normalized))
        {
            return false;
        }

        return await _db.Links
            .IncludeSoftDeleted()
            .AnyAsync(l => l.DomainId == domainId && l.Slug == normalized, cancellationToken);
    }

    /// <summary>Lists links of the tenant in scope, newest first, with keyset paging.</summary>
    /// <param name="query">Filter and page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page and the cursor for the next one.</returns>
    public async Task<PagedResponse<Link>> ListAsync(
        LinkListQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);

        IQueryable<Link> links = _db.Links.AsNoTracking();

        if (query.IncludeQuarantined)
        {
            links = links.IncludeSoftDeleted();
        }

        if (query.DomainId is Guid domainId)
        {
            links = links.Where(l => l.DomainId == domainId);
        }

        if (query.CampaignId is Guid campaignId)
        {
            links = links.Where(l => l.CampaignId == campaignId);
        }

        if (query.IsActive is bool isActive)
        {
            links = links.Where(l => l.IsActive == isActive);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            string escaped = query.Search.Trim()
                .Replace(@"\", @"\\", StringComparison.Ordinal)
                .Replace("%", @"\%", StringComparison.Ordinal)
                .Replace("_", @"\_", StringComparison.Ordinal);
            string pattern = string.Create(CultureInfo.InvariantCulture, $"%{escaped}%");
            links = links.Where(l =>
                EF.Functions.ILike(l.Slug, pattern, @"\")
                || (l.Title != null && EF.Functions.ILike(l.Title, pattern, @"\")));
        }

        if (query.Tags is { Count: > 0 } tags)
        {
            // Array containment, which is what the GIN index on tags answers.
            List<string> required = [.. tags];
            links = links.Where(l => required.All(tag => l.Tags.Contains(tag)));
        }

        if (KeysetCursor.TryDecode(query.Cursor, out DateTimeOffset cursorCreatedAt, out long cursorId))
        {
            links = links.Where(l =>
                l.CreatedAt < cursorCreatedAt
                || (l.CreatedAt == cursorCreatedAt && l.Id < cursorId));
        }

        List<Link> page = await links
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Take(query.Limit)
            .ToListAsync(cancellationToken);

        string? nextCursor = page.Count == query.Limit
            ? KeysetCursor.Encode(page[^1].CreatedAt, page[^1].Id)
            : null;

        return new PagedResponse<Link> { Items = page, NextCursor = nextCursor };
    }

    /// <summary>Creates a link and its first revision.</summary>
    /// <param name="link">The link. Its identifier must already be set (a Snowflake).</param>
    /// <param name="createdBy">Operator creating it, recorded on the revision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored link.</returns>
    /// <exception cref="ArgumentException">The identifier or the slug is missing or unusable.</exception>
    public Task<Link> AddAsync(
        Link link,
        Guid? createdBy,
        CancellationToken cancellationToken) =>
        AddAsync(link, createdBy, announce: null, cancellationToken);

    /// <summary>
    /// Creates a link and its first revision, and puts the event that announces it on the webhook
    /// outbox in the same transaction.
    /// </summary>
    /// <param name="link">The link. Its identifier and its tenant must already be set.</param>
    /// <param name="createdBy">Operator creating it, recorded on the revision.</param>
    /// <param name="announce">
    /// Renders the event from the link as it will be stored, or <see langword="null"/> for none.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored link.</returns>
    /// <exception cref="ArgumentException">The identifier, the tenant or the slug is missing or unusable.</exception>
    /// <remarks>
    /// The link, its revision and the delivery rows go out in one <c>SaveChanges</c>, so either all
    /// of them are stored or none is. A refused insert takes its rows back out of the change tracker:
    /// left there, the next save on the same context — the next row of a bulk import — would try
    /// them again and fail with the same error.
    /// </remarks>
    public async Task<Link> AddAsync(
        Link link,
        Guid? createdBy,
        Func<Link, OutboxEvent>? announce,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);

        if (link.Id == 0)
        {
            throw new ArgumentException(
                "A link identifier is minted by the application before the insert, never by the " +
                "database.",
                nameof(link));
        }

        if (!SlugPolicy.TryNormalize(link.Slug, out string normalized))
        {
            throw new ArgumentException("The slug is not usable.", nameof(link));
        }

        if (announce is not null && link.TenantId == Guid.Empty)
        {
            throw new ArgumentException("An announced link must name its tenant.", nameof(link));
        }

        link.Slug = normalized;
        link.Version = 1;

        DateTimeOffset now = _timeProvider.GetUtcNow();
        LinkVersion revision = LinkRevisions.Create(link, createdBy, changeNote: null, now);
        List<WebhookDelivery> deliveries = await PrepareAnnouncementAsync(link, announce, now, cancellationToken);

        _db.Links.Add(link);
        _db.LinkVersions.Add(revision);
        _db.WebhookDeliveries.AddRange(deliveries);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            _db.Entry(link).State = EntityState.Detached;
            _db.Entry(revision).State = EntityState.Detached;

            foreach (WebhookDelivery delivery in deliveries)
            {
                _db.Entry(delivery).State = EntityState.Detached;
            }

            throw;
        }

        return link;
    }

    /// <summary>
    /// Saves a change to a link and appends the revision that records it.
    /// </summary>
    /// <param name="link">The link, already carrying the new values.</param>
    /// <param name="changedBy">Operator making the change.</param>
    /// <param name="changeNote">Why the change was made.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new version number.</returns>
    /// <remarks>
    /// The version increment and the history row are written in the same transaction as the change
    /// itself. A history that can lag behind the object it describes is not a history, and after an
    /// incident the question is always "what exactly was this link serving at that moment".
    /// </remarks>
    public Task<int> UpdateAsync(
        Link link,
        Guid? changedBy,
        string? changeNote,
        CancellationToken cancellationToken) =>
        UpdateAsync(link, changedBy, changeNote, announce: null, cancellationToken);

    /// <summary>
    /// Saves a change to a link, appends the revision that records it, and puts the event that
    /// announces it on the webhook outbox, all in one transaction.
    /// </summary>
    /// <param name="link">The link, already carrying the new values.</param>
    /// <param name="changedBy">Operator making the change.</param>
    /// <param name="changeNote">Why the change was made.</param>
    /// <param name="announce">
    /// Renders the event from the link as it will be stored, new version included, or
    /// <see langword="null"/> for none.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new version number.</returns>
    /// <remarks>
    /// A change refused by the version check is refused before the event is written, so a write
    /// that did not happen is never announced.
    /// </remarks>
    public async Task<int> UpdateAsync(
        Link link,
        Guid? changedBy,
        string? changeNote,
        Func<Link, OutboxEvent>? announce,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);

        if (!SlugPolicy.TryNormalize(link.Slug, out string normalized))
        {
            throw new ArgumentException("The slug is not usable.", nameof(link));
        }

        link.Slug = normalized;
        int readVersion = link.Version;
        link.Version = readVersion + 1;

        // Reads are untracked, so the instance handed in is usually a stranger to the change
        // tracker and Update attaches it. When the same unit of work also created or loaded this
        // link, a second instance with the same key cannot be attached; the values are copied onto
        // the tracked one instead, and it is the tracked instance the revision is taken from.
        Link tracked = _db.Links.Local.FirstOrDefault(candidate => candidate.Id == link.Id) ?? link;

        if (!ReferenceEquals(tracked, link))
        {
            _db.Entry(tracked).CurrentValues.SetValues(link);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        LinkVersion revision = LinkRevisions.Create(tracked, changedBy, changeNote, now);
        List<WebhookDelivery> deliveries = await PrepareAnnouncementAsync(tracked, announce, now, cancellationToken);

        await WriteVersionedAsync(tracked, readVersion, revision, deliveries, cancellationToken);

        return tracked.Version;
    }

    /// <summary>
    /// Renders the event that announces a link write and builds its delivery rows, without adding
    /// them to the context.
    /// </summary>
    /// <param name="link">The link as it will be stored.</param>
    /// <param name="announce">Renders the event, or <see langword="null"/> for none.</param>
    /// <param name="now">The instant of the write.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One row per subscription that asked for the event, possibly none.</returns>
    private async Task<List<WebhookDelivery>> PrepareAnnouncementAsync(
        Link link,
        Func<Link, OutboxEvent>? announce,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (announce is null)
        {
            return [];
        }

        OutboxEvent announcement = announce(link);

        return await WebhookRepository.PrepareDeliveriesAsync(
            _db,
            link.TenantId,
            announcement.EventType,
            announcement.PayloadJson,
            now,
            cancellationToken);
    }

    /// <summary>
    /// Writes a changed link and its history row: the row first, guarded by the version it was
    /// read at, then the history row, in one transaction.
    /// </summary>
    /// <param name="link">The link, carrying the new values and the new version.</param>
    /// <param name="readVersion">The version the caller read; the UPDATE is conditional on it.</param>
    /// <param name="revision">The history row for the new version.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="DbUpdateConcurrencyException">
    /// The row no longer carries <paramref name="readVersion"/>: another edit or a quarantine
    /// landed in between, and this write would have reversed it.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Two saves rather than one. Staged together, EF Core batches the history INSERT ahead of the
    /// UPDATE, and a stale write then trips the unique index on (link_id, version) before the
    /// version check ever runs - the right refusal for the wrong reason. Saved in this order a
    /// stale write is a <see cref="DbUpdateConcurrencyException"/> and nothing else.
    /// </para>
    /// <para>
    /// The transaction runs through the retrying execution strategy, which may replay the whole
    /// delegate after a transient failure. Every attempt therefore re-marks the row as a full
    /// update guarded by <paramref name="readVersion"/> and the history row as a pending insert,
    /// whatever an earlier attempt left in the change tracker.
    /// </para>
    /// </remarks>
    internal Task WriteVersionedAsync(
        Link link,
        int readVersion,
        LinkVersion revision,
        CancellationToken cancellationToken) =>
        WriteVersionedAsync(link, readVersion, revision, deliveries: [], cancellationToken);

    /// <summary>
    /// Writes a changed link, its history row and the outbox rows that announce the change, in one
    /// transaction.
    /// </summary>
    /// <param name="link">The link, carrying the new values and the new version.</param>
    /// <param name="readVersion">The version the caller read; the UPDATE is conditional on it.</param>
    /// <param name="revision">The history row for the new version.</param>
    /// <param name="deliveries">Webhook deliveries written with the history row, possibly none.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="DbUpdateConcurrencyException">
    /// The row no longer carries <paramref name="readVersion"/>; nothing was written.
    /// </exception>
    /// <remarks>
    /// The deliveries are re-marked as pending inserts on every attempt, like the history row, so a
    /// replayed transaction writes each of them exactly once.
    /// </remarks>
    internal async Task WriteVersionedAsync(
        Link link,
        int readVersion,
        LinkVersion revision,
        IReadOnlyList<WebhookDelivery> deliveries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deliveries);

        IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(
            async token =>
            {
                await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(token);

                EntityEntry<Link> row = _db.Entry(link);
                row.State = EntityState.Modified;
                row.Property(l => l.Version).OriginalValue = readVersion;
                await _db.SaveChangesAsync(token);

                _db.Entry(revision).State = EntityState.Added;

                foreach (WebhookDelivery delivery in deliveries)
                {
                    _db.Entry(delivery).State = EntityState.Added;
                }

                await _db.SaveChangesAsync(token);

                await transaction.CommitAsync(token);
            },
            cancellationToken);
    }

    /// <summary>Whether a link of the tenant in scope has an abuse report nobody has decided yet.</summary>
    /// <param name="id">The link identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> while a report is new, triaged or confirmed.</returns>
    /// <remarks>
    /// <c>abuse_reports</c> references <c>links</c> with a cascading delete, so deleting such a link
    /// would delete the notice with it, before anybody has looked at it.
    /// </remarks>
    public Task<bool> HasUndecidedAbuseReportsAsync(long id, CancellationToken cancellationToken) =>
        _db.AbuseReports
            .AsNoTracking()
            .AnyAsync(r => r.LinkId == id && r.Status != "rejected" && r.Status != "resolved", cancellationToken);

    /// <summary>Deletes a link of the tenant in scope, with its revisions.</summary>
    /// <param name="id">The link identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a row was removed.</returns>
    /// <remarks>
    /// Deleting is for a link the tenant created by mistake. A link withdrawn for abuse is
    /// quarantined instead, never deleted, so that it keeps answering 410 with an explanation and
    /// the forensic trail survives.
    /// </remarks>
    public async Task<bool> RemoveAsync(long id, CancellationToken cancellationToken)
    {
        Link? link = await _db.Links.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (link is null)
        {
            return false;
        }

        _db.Links.Remove(link);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Reads the revisions of a link, newest first.</summary>
    /// <param name="linkId">The link identifier.</param>
    /// <param name="limit">Maximum number of rows.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The revisions, or an empty list when the link is not the tenant's.</returns>
    public async Task<IReadOnlyList<LinkVersion>> GetRevisionsAsync(
        long linkId,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        // link_versions has no tenant column; the join through the tenant filtered link is what
        // scopes it.
        IQueryable<LinkVersion> query =
            from revision in _db.LinkVersions.AsNoTracking()
            join link in _db.Links.AsNoTracking().IncludeSoftDeleted()
                on revision.LinkId equals link.Id
            where revision.LinkId == linkId
            orderby revision.Version descending
            select revision;

        return await query.Take(limit).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Builds the snapshot the edge caches for one short URL.
    /// </summary>
    /// <param name="host">The host of the short URL.</param>
    /// <param name="slug">The slug of the short URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot, or <see langword="null"/> when host or slug is unknown.</returns>
    /// <remarks>
    /// <para>
    /// This is the control-plane twin of the Dapper query on the resolve path: the same shape, built
    /// for cache warming, previews and the rule simulator, where an extra hundred microseconds do
    /// not matter and the convenience does. The resolve path itself never calls it.
    /// </para>
    /// <para>
    /// Quarantined links are deliberately included. The edge has to find one in order to answer 410
    /// Gone rather than 404, and <see cref="LinkSnapshot.GetServeState"/> makes that decision from
    /// <see cref="LinkSnapshot.QuarantinedAt"/> — which it can only do if the row reaches it.
    /// </para>
    /// </remarks>
    public async Task<LinkSnapshot?> GetSnapshotAsync(
        string host,
        string slug,
        CancellationToken cancellationToken)
    {
        if (!HostNormalizer.TryNormalize(host, out string normalizedHost)
            || !SlugPolicy.TryNormalize(slug, out string normalizedSlug))
        {
            return null;
        }

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "a short URL identifies its tenant through the host, which is what this lookup resolves");

        var row = await (
            from link in _db.Links.AsNoTracking().AcrossTenants().IncludeSoftDeleted()
            join domain in _db.Domains.AsNoTracking().AcrossTenants() on link.DomainId equals domain.Id
            join tenant in _db.Tenants.AsNoTracking().AcrossTenants() on link.TenantId equals tenant.Id
            where domain.Host == normalizedHost && link.Slug == normalizedSlug
            select new
            {
                Link = link,
                DomainConsentOverride = domain.ConsentModeOverride,
                TenantConsentMode = tenant.ConsentMode,
            }).FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return null;
        }

        var apps = await (
            from app in _db.Apps.AsNoTracking().AcrossTenants()
            join pairing in _db.AppDomains.AsNoTracking() on app.Id equals pairing.AppId
            where pairing.DomainId == row.Link.DomainId
            select new { app.Platform, app.CustomScheme, app.StoreUrl }).ToListAsync(cancellationToken);

        var ios = apps.Find(a => a.Platform == AppRepository.IosPlatform);
        var android = apps.Find(a => a.Platform == AppRepository.AndroidPlatform);

        Link entity = row.Link;

        return new LinkSnapshot
        {
            Id = entity.Id,
            TenantId = entity.TenantId,
            DomainId = entity.DomainId,
            Slug = entity.Slug,
            TargetUrl = entity.TargetUrl,
            DeeplinkPath = entity.DeeplinkPath,
            RoutingRules = JsonColumn.ReadRoutingRules(entity.RoutingRules),
            Og = JsonColumn.ReadOgMeta(entity.OgMeta),
            Utm = JsonColumn.ReadStringMap(entity.Utm),
            Title = entity.Title,
            CampaignId = entity.CampaignId,
            IsActive = entity.IsActive,
            StartsAt = entity.StartsAt,
            ExpiresAt = entity.ExpiresAt,
            ExpiredUrl = entity.ExpiredUrl,
            QuarantinedAt = entity.QuarantinedAt,
            TenantConsentMode = ConsentModeText.Parse(row.TenantConsentMode),
            DomainConsentMode = ConsentModeText.ParseOptional(row.DomainConsentOverride),
            IosCustomScheme = ios?.CustomScheme,
            AndroidCustomScheme = android?.CustomScheme,
            IosStoreUrl = ios?.StoreUrl,
            AndroidStoreUrl = android?.StoreUrl,
        };
    }

}
