using Kyberware.Domain.Primitives;
using Kyberware.Domain.WellKnown;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes registered applications and their pairing with domains.
/// </summary>
public sealed class AppRepository
{
    /// <summary>The order of the applications: by platform, then by bundle identifier.</summary>
    public static readonly PageOrder<App> Order = PageOrder.Ascending("apps", (App a) => a.Platform, a => a.BundleId);

    /// <summary>Stored platform value for an iOS application.</summary>
    public const string IosPlatform = "ios";

    /// <summary>Stored platform value for an Android application.</summary>
    public const string AndroidPlatform = "android";

    /// <summary>
    /// The most applications that one domain can have. An edge node builds the association files of a domain from all of them, and
    /// all tenants share its memory.
    /// </summary>
    public const int MaxAppsPerDomain = 100;

    private readonly KyberwareDbContext _db;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The control-plane context.</param>
    public AppRepository(KyberwareDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
    }

    /// <summary>Loads one application of the tenant in scope.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The application, or <see langword="null"/>.</returns>
    public async Task<App?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        return await _db.Apps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
    }

    /// <summary>Lists the applications of the tenant in scope.</summary>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The applications, grouped by platform then bundle identifier.</returns>
    public Task<PagedResponse<App>> ListAsync(PageRequest page, CancellationToken cancellationToken) =>
        _db.Apps.AsNoTracking().ToPageAsync(Order, page, cancellationToken);

    /// <summary>Registers an application for the tenant in scope.</summary>
    /// <param name="app">The application to add.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored application.</returns>
    public async Task<App> AddAsync(App app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        _db.Apps.Add(app);
        await _db.SaveChangesAsync(cancellationToken);
        return app;
    }

    /// <summary>Changes an application of the tenant in scope, as it is stored at this moment.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="change">Changes the application. It runs again when the transaction is repeated.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The changed application, or <see langword="null"/> when it does not exist.</returns>
    /// <remarks>
    /// The row stays locked until the end of the transaction, so two requests that replace the domains of the application run
    /// one after the other. Two changes of different members do not need the lock, because only the changed columns are
    /// written. New installations and keys of the application refer to this row and do not wait: a <c>FOR NO KEY UPDATE</c>
    /// lock lets them pass.
    /// </remarks>
    public Task<App?> ChangeAsync(Guid id, Action<App> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        return _db.InTransactionAsync(
            async token =>
            {
                App? app = await _db.Apps
                    .FromSql($"SELECT * FROM apps WHERE tenant_id = {_db.TenantFilterValue} AND id = {id} FOR NO KEY UPDATE")
                    .FirstOrDefaultAsync(token);

                if (app is null)
                {
                    return null;
                }

                change(app);
                await _db.SaveChangesAsync(token);

                return app;
            },
            cancellationToken);
    }

    /// <summary>Removes an application of the tenant in scope.</summary>
    /// <param name="id">The application identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a row was removed.</returns>
    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Apps.Where(a => a.Id == id).ExecuteDeleteAsync(cancellationToken) > 0;

    /// <summary>Pairs an application with a domain, so the host advertises it.</summary>
    /// <param name="appId">The application.</param>
    /// <param name="domainId">The domain.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the pairing was created, <see langword="false"/> when
    /// it already existed.</returns>
    /// <exception cref="InvalidOperationException">Either side belongs to another tenant.</exception>
    /// <exception cref="DomainFullException">The domain has <see cref="MaxAppsPerDomain"/> applications or more.</exception>
    /// <remarks>
    /// <c>app_domains</c> carries no tenant column, so both ends are loaded through the tenant
    /// filter first. That check is not decoration: it is the only thing standing between a caller
    /// with a foreign identifier and a row that would make one tenant's host advertise another
    /// tenant's application.
    /// </remarks>
    public async Task<bool> AttachDomainAsync(
        Guid appId,
        Guid domainId,
        CancellationToken cancellationToken)
    {
        bool appIsOurs = await _db.Apps.AnyAsync(a => a.Id == appId, cancellationToken);

        // The lock waits for a request that is deleting the domain. Without it, the domain would still be there, and the
        // foreign key would then refuse the pair.
        LinkDomain? domain = await _db.Domains
            .FromSql($"SELECT * FROM domains WHERE tenant_id = {_db.TenantFilterValue} AND id = {domainId} FOR KEY SHARE")
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

        if (!appIsOurs || domain is null)
        {
            throw new InvalidOperationException(
                "The application and the domain must both belong to the tenant in scope.");
        }

        bool exists = await _db.AppDomains
            .AnyAsync(ad => ad.AppId == appId && ad.DomainId == domainId, cancellationToken);

        if (exists)
        {
            return false;
        }

        // Two requests at the same moment would each count without the other one. The lock on the tenant makes them take turns. A
        // lock on the domain could let two requests with several domains wait for each other.
        _ = await _db.Tenants
            .FromSql($"SELECT * FROM tenants WHERE id = {_db.TenantFilterValue} FOR NO KEY UPDATE")
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);

        if (await _db.AppDomains.CountAsync(ad => ad.DomainId == domainId, cancellationToken) is >= MaxAppsPerDomain and int count)
        {
            throw new DomainFullException(domain.Host, count);
        }

        _db.AppDomains.Add(new AppDomainEntity { AppId = appId, DomainId = domainId });
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Removes the pairing of an application and a domain.</summary>
    /// <param name="appId">The application.</param>
    /// <param name="domainId">The domain.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a pairing was removed.</returns>
    public async Task<bool> DetachDomainAsync(
        Guid appId,
        Guid domainId,
        CancellationToken cancellationToken)
    {
        bool appIsOurs = await _db.Apps.AnyAsync(a => a.Id == appId, cancellationToken);
        if (!appIsOurs)
        {
            return false;
        }

        // Somebody can delete the domain at the same moment, and the pair with it. Then there is nothing to remove.
        return await _db.AppDomains
            .Where(ad => ad.AppId == appId && ad.DomainId == domainId)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    /// <summary>Lists the applications a host advertises, for one platform.</summary>
    /// <param name="host">The host, normalized before the lookup.</param>
    /// <param name="platform">Stored platform value, <c>ios</c> or <c>android</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The applications paired with that host.</returns>
    public async Task<IReadOnlyList<App>> ListForHostAsync(
        string host,
        string platform,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platform);

        if (!HostNormalizer.TryNormalize(host, out string normalized))
        {
            return [];
        }

        // Association files are served for a host, and a host belongs to exactly one tenant, so the
        // lookup itself is what establishes which tenant is involved.
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "association files are built per host, before a tenant is in scope");

        IQueryable<App> query =
            from app in _db.Apps.AsNoTracking().AcrossTenants()
            join pairing in _db.AppDomains.AsNoTracking() on app.Id equals pairing.AppId
            join domain in _db.Domains.AsNoTracking().AcrossTenants() on pairing.DomainId equals domain.Id
            where app.Platform == platform && domain.Host == normalized
            orderby app.BundleId
            select app;

        return await query.ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Builds the Apple App Site Association entries for a host.
    /// </summary>
    /// <param name="host">The host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries, empty when the host advertises no iOS application.</returns>
    /// <remarks>
    /// An application with no team identifier is skipped rather than rendered with a placeholder:
    /// an association file listing a malformed application identifier is worse than one that omits
    /// it, because iOS rejects the whole file rather than the bad entry.
    /// </remarks>
    public async Task<IReadOnlyList<AasaAppEntry>> GetAasaEntriesAsync(
        string host,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<App> apps = await ListForHostAsync(host, IosPlatform, cancellationToken);
        List<AasaAppEntry> entries = new(apps.Count);

        foreach (App app in apps)
        {
            if (string.IsNullOrWhiteSpace(app.TeamId) || string.IsNullOrWhiteSpace(app.BundleId))
            {
                continue;
            }

            entries.Add(new AasaAppEntry
            {
                AppId = string.Create(CultureInfo.InvariantCulture, $"{app.TeamId}.{app.BundleId}"),
                AppClipAppId = string.IsNullOrWhiteSpace(app.AppClipBundleId)
                    ? null
                    : string.Create(CultureInfo.InvariantCulture, $"{app.TeamId}.{app.AppClipBundleId}"),
                Components = WellKnownBuilder.DefaultComponents,
            });
        }

        return entries;
    }

    /// <summary>
    /// Builds the Digital Asset Links entries for a host.
    /// </summary>
    /// <param name="host">The host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries, empty when the host advertises no Android application.</returns>
    /// <remarks>
    /// Both fingerprint lists are published. The Play App Signing fingerprint is the one that
    /// matters for an application distributed through the Play Store, but a build installed from a
    /// developer machine is signed with the upload certificate, and dropping either list breaks one
    /// of the two.
    /// </remarks>
    public async Task<IReadOnlyList<AndroidAppEntry>> GetAssetLinkEntriesAsync(
        string host,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<App> apps = await ListForHostAsync(host, AndroidPlatform, cancellationToken);
        List<AndroidAppEntry> entries = new(apps.Count);

        foreach (App app in apps)
        {
            List<string> fingerprints = new(
                app.PlaySigningFingerprints.Count + app.CertFingerprints.Count);
            fingerprints.AddRange(app.PlaySigningFingerprints);

            foreach (string fingerprint in app.CertFingerprints)
            {
                if (!fingerprints.Contains(fingerprint, StringComparer.OrdinalIgnoreCase))
                {
                    fingerprints.Add(fingerprint);
                }
            }

            if (string.IsNullOrWhiteSpace(app.BundleId) || fingerprints.Count == 0)
            {
                continue;
            }

            entries.Add(new AndroidAppEntry
            {
                PackageName = app.BundleId,
                Sha256CertFingerprints = fingerprints,
                DynamicComponents = WellKnownBuilder.DefaultComponents,
            });
        }

        return entries;
    }
}
