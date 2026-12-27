using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Primitives;
using Kyberware.Persistence.Internal;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes links, their revision history and the snapshot the edge caches.
/// </summary>
public sealed class LinkRepository
{
    /// <summary>The order of the short links: newest first.</summary>
    public static readonly PageOrder<Link> Order = PageOrder.Descending("links", (Link l) => l.CreatedAt, l => l.Id);

    /// <summary>The order of the versions of a short link: newest first.</summary>
    public static readonly PageOrder<LinkVersion> RevisionOrder =
        PageOrder.Descending("link-versions", (LinkVersion v) => v.Version);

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
    /// <param name="query">Filter.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page and the cursor for the next one.</returns>
    public async Task<PagedResponse<Link>> ListAsync(
        LinkListQuery query,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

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

        return await links.ToPageAsync(Order, page, cancellationToken);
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

        return await _db.InTransactionAsync(
            async token =>
            {
                link.Version = readVersion + 1;

                // Reads are untracked, so the instance handed in is usually a stranger to the change
                // tracker and Update attaches it. When the transaction also created or loaded this
                // link, a second instance with the same key cannot be attached; the values are copied
                // onto the tracked one instead, and it is the tracked instance the revision is taken
                // from.
                Link tracked = _db.Links.Local.FirstOrDefault(candidate => candidate.Id == link.Id) ?? link;

                if (!ReferenceEquals(tracked, link))
                {
                    _db.Entry(tracked).CurrentValues.SetValues(link);
                }

                DateTimeOffset now = _timeProvider.GetUtcNow();
                LinkVersion revision = LinkRevisions.Create(tracked, changedBy, changeNote, now);
                List<WebhookDelivery> deliveries = await PrepareAnnouncementAsync(tracked, announce, now, token);

                await WriteVersionedAsync(tracked, readVersion, revision, deliveries, token);

                return tracked.Version;
            },
            cancellationToken);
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
    /// Writes a changed link, its history row and the outbox rows that announce the change, inside the
    /// transaction of the caller.
    /// </summary>
    /// <param name="link">The link, carrying the new values and the new version.</param>
    /// <param name="readVersion">The version the caller read; the UPDATE is conditional on it.</param>
    /// <param name="revision">The history row for the new version.</param>
    /// <param name="deliveries">Webhook deliveries written with the history row, possibly none.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="DbUpdateConcurrencyException">
    /// The row no longer carries <paramref name="readVersion"/>: another edit or a quarantine
    /// landed in between, and this write would have reversed it. Nothing was written.
    /// </exception>
    /// <remarks>
    /// Two saves rather than one. Staged together, EF Core batches the history INSERT ahead of the
    /// UPDATE, and a stale write then trips the unique index on (link_id, version) before the
    /// version check ever runs - the right refusal for the wrong reason. Saved in this order a
    /// stale write is a <see cref="DbUpdateConcurrencyException"/> and nothing else.
    /// </remarks>
    internal async Task WriteVersionedAsync(
        Link link,
        int readVersion,
        LinkVersion revision,
        IReadOnlyList<WebhookDelivery> deliveries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deliveries);

        EntityEntry<Link> row = _db.Entry(link);
        row.State = EntityState.Modified;
        row.Property(l => l.Version).OriginalValue = readVersion;
        await _db.SaveChangesAsync(cancellationToken);

        _db.LinkVersions.Add(revision);
        _db.WebhookDeliveries.AddRange(deliveries);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Deletes a link of the tenant in scope, with its revisions, unless it is quarantined or has an abuse report
    /// that is not closed.
    /// </summary>
    /// <param name="id">The link identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened to the link.</returns>
    /// <remarks>
    /// <para>
    /// Deleting is for a link the tenant created by mistake. A link withdrawn for abuse is
    /// quarantined instead, never deleted, so that it keeps answering 410 with an explanation and
    /// the forensic trail survives.
    /// </para>
    /// <para>
    /// <c>abuse_reports</c> references <c>links</c> with a cascading delete, so deleting a reported link
    /// would delete the notice with it, before anybody has looked at it. The check therefore has to
    /// hold until the link is gone: storing a report takes a key share lock on its link, and the lock
    /// taken here waits for a report that is under way and holds back the next one.
    /// </para>
    /// </remarks>
    public Task<LinkRemoval> RemoveAsync(long id, CancellationToken cancellationToken) =>
        _db.InTransactionAsync(
            async token =>
            {
                Link? link = await _db.Links
                    .FromSql($"SELECT * FROM links WHERE tenant_id = {_db.TenantFilterValue} AND id = {id} FOR UPDATE")
                    .IncludeSoftDeleted()
                    .FirstOrDefaultAsync(token);

                if (link is null)
                {
                    return LinkRemoval.NotFound;
                }

                if (link.QuarantinedAt is not null)
                {
                    return LinkRemoval.Quarantined;
                }

                if (await HasOpenAbuseReportAsync(id, token))
                {
                    return LinkRemoval.Reported;
                }

                _db.Links.Remove(link);
                await _db.SaveChangesAsync(token);

                return LinkRemoval.Removed;
            },
            cancellationToken);

    /// <summary>
    /// Whether a link has an abuse report that is not closed, for the rest of the transaction.
    /// </summary>
    /// <param name="linkId">The link, locked by the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> while a report is new, triaged or confirmed.</returns>
    /// <remarks>
    /// A closed report can be decided again, so its row is locked as well, and a decision under way is
    /// waited for. The statuses are compared here and not in the query: PostgreSQL may apply a
    /// condition before it takes the lock, and would then pass over a report by the status it had.
    /// </remarks>
    private async Task<bool> HasOpenAbuseReportAsync(long linkId, CancellationToken cancellationToken)
    {
        List<string> statuses = await _db.AbuseReports
            .FromSql($"SELECT * FROM abuse_reports WHERE link_id = {linkId} FOR SHARE")
            .Select(r => r.Status)
            .ToListAsync(cancellationToken);

        return statuses.Exists(static status => status is not ("rejected" or "resolved"));
    }

    /// <summary>Reads the revisions of a link, newest first.</summary>
    /// <param name="linkId">The link identifier.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The revisions, or an empty list when the link is not the tenant's.</returns>
    public async Task<PagedResponse<LinkVersion>> GetRevisionsAsync(
        long linkId,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        // link_versions has no tenant column; the join through the tenant filtered link is what
        // scopes it.
        IQueryable<LinkVersion> query =
            from revision in _db.LinkVersions.AsNoTracking()
            join link in _db.Links.AsNoTracking().IncludeSoftDeleted()
                on revision.LinkId equals link.Id
            where revision.LinkId == linkId
            select revision;

        return await query.ToPageAsync(RevisionOrder, page, cancellationToken);
    }

    /// <summary>Reads a link as one of its revisions stored it.</summary>
    /// <param name="revision">The revision.</param>
    /// <param name="current">The link as it is now.</param>
    /// <returns>The link at that revision, or <see langword="null"/> when the stored document cannot be read.</returns>
    public static Link? StateAt(LinkVersion revision, Link current) => LinkRevisions.Read(revision, current);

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
