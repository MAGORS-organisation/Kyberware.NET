using Microsoft.EntityFrameworkCore;

namespace Kyberware.Control.Features.Apps;

/// <summary>
/// Reads and writes which hosts advertise which applications.
/// </summary>
/// <remarks>
/// <para>
/// <c>app_domains</c> carries no tenant column, so every query here
/// reaches it only through the tenant-filtered <c>apps</c> and <c>domains</c> tables. That join is
/// not decoration: it is the only thing standing between a caller with a foreign identifier and a
/// row that would make one tenant's host advertise another tenant's application.
/// </para>
/// <para>
/// The context is used directly rather than through a repository because
/// <see cref="AppRepository"/> already owns the guarded single-pair operations, and what is missing
/// is only the set-shaped reads this feature needs.
/// </para>
/// </remarks>
public sealed class AppDomainPairings
{
    private readonly KyberwareDbContext _db;
    private readonly AppRepository _apps;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The control-plane context.</param>
    /// <param name="apps">Application storage, which owns the guarded pair operations.</param>
    public AppDomainPairings(KyberwareDbContext db, AppRepository apps)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(apps);

        _db = db;
        _apps = apps;
    }

    /// <summary>Reads the domains one application is paired with.</summary>
    /// <param name="appId">The application.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domain identifiers, empty when the application is not the tenant's.</returns>
    public async Task<IReadOnlyList<Guid>> ForAppAsync(Guid appId, CancellationToken cancellationToken)
    {
        return await (
            from pairing in _db.AppDomains.AsNoTracking()
            join app in _db.Apps.AsNoTracking() on pairing.AppId equals app.Id
            join domain in _db.Domains.AsNoTracking() on pairing.DomainId equals domain.Id
            where pairing.AppId == appId
            select pairing.DomainId).ToListAsync(cancellationToken);
    }

    /// <summary>Reads the pairings of some applications of the tenant.</summary>
    /// <param name="appIds">The applications.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Application identifier to domain identifiers.</returns>
    public async Task<ILookup<Guid, Guid>> ForAppsAsync(
        IReadOnlyCollection<Guid> appIds,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from pairing in _db.AppDomains.AsNoTracking()
            join app in _db.Apps.AsNoTracking() on pairing.AppId equals app.Id
            join domain in _db.Domains.AsNoTracking() on pairing.DomainId equals domain.Id
            where appIds.Contains(pairing.AppId)
            select new { pairing.AppId, pairing.DomainId }).ToListAsync(cancellationToken);

        return rows.ToLookup(row => row.AppId, row => row.DomainId);
    }

    /// <summary>Resolves domain identifiers to their hosts.</summary>
    /// <param name="domainIds">The domains.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hosts of the domains that belong to the tenant.</returns>
    public async Task<IReadOnlyList<string>> HostsAsync(
        IReadOnlyList<Guid> domainIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainIds);

        if (domainIds.Count == 0)
        {
            return [];
        }

        List<Guid> ids = [.. domainIds];

        return await _db.Domains
            .AsNoTracking()
            .Where(d => ids.Contains(d.Id))
            .Select(d => d.Host)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Names each domain of a request that the tenant does not have.</summary>
    /// <param name="desired">The domains that an application should be paired with.</param>
    /// <param name="errors">The errors of the request. Each such domain adds one, with its place in the list.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the domains are checked.</returns>
    /// <remarks>
    /// The error is the same for a domain of another tenant. "That domain is not yours" would confirm that it exists.
    /// </remarks>
    public async Task ValidateAsync(
        IReadOnlyList<Guid> desired,
        Dictionary<string, string[]> errors,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(errors);

        if (desired.Count == 0)
        {
            return;
        }

        List<Guid> ids = [.. desired];
        HashSet<Guid> known = await _db.Domains
            .AsNoTracking()
            .Where(d => ids.Contains(d.Id))
            .Select(d => d.Id)
            .ToHashSetAsync(cancellationToken);

        for (int i = 0; i < ids.Count; i++)
        {
            if (!known.Contains(ids[i]))
            {
                errors[string.Create(CultureInfo.InvariantCulture, $"domain_ids[{i}]")] = ["The domain does not exist."];
            }
        }
    }

    /// <summary>
    /// Makes the pairings of an application exactly the requested set.
    /// </summary>
    /// <param name="appId">The application.</param>
    /// <param name="desired">The domains it should be paired with, checked by <see cref="ValidateAsync"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pairings that now exist.</returns>
    public async Task<IReadOnlyList<Guid>> ReplaceAsync(
        Guid appId,
        IReadOnlyList<Guid> desired,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(desired);

        IReadOnlyList<Guid> current = await ForAppAsync(appId, cancellationToken);
        HashSet<Guid> wanted = [.. desired];
        HashSet<Guid> have = [.. current];

        foreach (Guid domainId in wanted)
        {
            if (have.Contains(domainId))
            {
                continue;
            }

            try
            {
                await _apps.AttachDomainAsync(appId, domainId, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // Somebody removed the domain after the check. Its pairings would be gone with it, so
                // the result is the same as for a removal after this change.
                continue;
            }
        }

        foreach (Guid domainId in have)
        {
            if (!wanted.Contains(domainId))
            {
                await _apps.DetachDomainAsync(appId, domainId, cancellationToken);
            }
        }

        return await ForAppAsync(appId, cancellationToken);
    }
}
