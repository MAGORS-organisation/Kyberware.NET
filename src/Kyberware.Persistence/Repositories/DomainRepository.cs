using Kyberware.Domain.Ports;
using Kyberware.Domain.Primitives;
using Kyberware.Persistence.Internal;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes link domains and their verification history.
/// </summary>
public sealed class DomainRepository
{
    private readonly KyberwareDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The control-plane context.</param>
    /// <param name="timeProvider">Clock used to stamp verification runs.</param>
    public DomainRepository(KyberwareDbContext db, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _db = db;
        _timeProvider = timeProvider;
    }

    /// <summary>Loads one domain of the tenant in scope.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domain, or <see langword="null"/>.</returns>
    public async Task<LinkDomain?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        return await _db.Domains
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
    }

    /// <summary>Lists the domains of the tenant in scope.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domains, ordered by host.</returns>
    public async Task<IReadOnlyList<LinkDomain>> ListAsync(CancellationToken cancellationToken)
    {
        return await _db.Domains
            .AsNoTracking()
            .OrderBy(d => d.Host)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Finds a domain of the tenant in scope by host.</summary>
    /// <param name="host">The host, normalized before the lookup.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domain, or <see langword="null"/>.</returns>
    public async Task<LinkDomain?> FindByHostAsync(string host, CancellationToken cancellationToken)
    {
        if (!HostNormalizer.TryNormalize(host, out string normalized))
        {
            return null;
        }

        return await _db.Domains
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Host == normalized, cancellationToken);
    }

    /// <summary>Registers a domain for the tenant in scope.</summary>
    /// <param name="domain">The domain to add. Its host is normalized before it is stored.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored domain.</returns>
    /// <exception cref="ArgumentException">The host cannot be normalized.</exception>
    public async Task<LinkDomain> AddAsync(LinkDomain domain, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domain);

        if (!HostNormalizer.TryNormalize(domain.Host, out string normalized))
        {
            throw new ArgumentException("The host is not a usable domain name.", nameof(domain));
        }

        domain.Host = normalized;
        _db.Domains.Add(domain);
        await _db.SaveChangesAsync(cancellationToken);
        return domain;
    }

    /// <summary>Saves changes made to a tracked domain.</summary>
    /// <param name="domain">The domain to update.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows written.</returns>
    public async Task<int> UpdateAsync(LinkDomain domain, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domain);

        _db.Domains.Update(domain);
        return await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Removes a domain of the tenant in scope.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a row was removed.</returns>
    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        LinkDomain? domain = await _db.Domains.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (domain is null)
        {
            return false;
        }

        _db.Domains.Remove(domain);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Takes <paramref name="host"/> from an inactive, unverified claim of another tenant that pre-dates
    /// <paramref name="createdBefore"/>, so that the owner of the host is not locked out.
    /// </summary>
    /// <param name="host">Normalized domain host.</param>
    /// <param name="createdBefore">Cutoff timestamp for stale claims.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domain that lost the host, or <see langword="null"/> when there is no such claim.</returns>
    /// <remarks>
    /// The other tenant keeps its domain and the links, because the domain can have served before the operator
    /// asked for a proof. Its new host never resolves (RFC 2606), thus it cannot stay the default for new links. The
    /// host is random, so nobody can register it first and block the takeover.
    /// </remarks>
    public async Task<LinkDomain?> TakeHostOfExpiredClaimAsync(
        string host,
        DateTimeOffset createdBefore,
        CancellationToken cancellationToken)
    {
        if (!HostNormalizer.TryNormalize(host, out string normalized))
        {
            return null;
        }

        Guid tenantId = _db.TenantFilterValue;
        string substitute = $"{Guid.NewGuid()}.invalid";

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "taking the host of an expired unverified custom domain claim so legitimate owners are not permanently locked out");

        int changed = await _db.Domains
            .AcrossTenants()
            .Where(d => d.Host == normalized
                && d.TenantId != tenantId
                && !d.IsActive
                && d.OwnershipVerifiedAt == null
                && d.CreatedAt < createdBefore)
            .ExecuteUpdateAsync(
                d => d.SetProperty(x => x.Host, substitute).SetProperty(x => x.IsDefault, false),
                cancellationToken);

        return changed == 0
            ? null
            : await _db.Domains.AcrossTenants().AsNoTracking().SingleAsync(d => d.Host == substitute, cancellationToken);
    }

    /// <summary>
    /// Appends a verification run and updates the summary columns of the domain.
    /// </summary>
    /// <param name="verification">The run to record. Its checked instant is filled in when unset.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The recorded run.</returns>
    /// <exception cref="InvalidOperationException">The domain does not belong to the tenant in scope.</exception>
    /// <remarks>
    /// The history row and the status column are written in one save. Keeping only the column would
    /// answer "is it broken now" but not "since when", which is the question an intermittent
    /// association file failure actually raises.
    /// </remarks>
    public async Task<DomainVerification> RecordVerificationAsync(
        DomainVerification verification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);

        // Load through the tenant filter first: domain_verifications carries no tenant column, so
        // this is the check that keeps a run from being written against a foreign domain.
        LinkDomain? domain = await _db.Domains
            .FirstOrDefaultAsync(d => d.Id == verification.DomainId, cancellationToken);

        if (domain is null)
        {
            throw new InvalidOperationException(
                "The domain does not exist or does not belong to the tenant in scope.");
        }

        Stage(domain, verification, _timeProvider.GetUtcNow());

        await _db.SaveChangesAsync(cancellationToken);
        return verification;
    }

    /// <summary>Adds a check row and applies its status to the domain, without saving.</summary>
    private void Stage(LinkDomain domain, DomainVerification verification, DateTimeOffset now)
    {
        if (verification.CheckedAt == default)
        {
            verification.CheckedAt = now;
        }

        _db.DomainVerifications.Add(verification);

        switch (verification.Kind)
        {
            case "aasa":
                domain.AasaStatus = verification.Status;
                break;
            case "assetlinks":
                domain.AssetlinksStatus = verification.Status;
                break;
            case "tls":
                domain.TlsStatus = verification.Status;
                break;
            default:
                break;
        }

        domain.LastVerifiedAt = verification.CheckedAt;
    }

    /// <summary>
    /// Records one verification pass of a domain of the tenant in scope and, when the pass failed,
    /// the event that announces it.
    /// </summary>
    /// <param name="domainId">The domain that was checked.</param>
    /// <param name="runs">One row per check of the pass.</param>
    /// <param name="failure">The <c>domain.verification_failed</c> event, or <see langword="null"/>
    /// when the pass succeeded.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the pass is recorded.</returns>
    /// <exception cref="ArgumentException">A run belongs to another domain.</exception>
    /// <remarks>
    /// One <c>SaveChangesAsync</c> is one transaction: the check rows, the domain's status and the
    /// outbox rows of the failure event commit together or not at all.
    /// </remarks>
    public async Task RecordVerificationRunAsync(
        Guid domainId,
        IReadOnlyList<DomainVerification> runs,
        OutboxEvent? failure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runs);

        // Load through the tenant filter: this is the check that keeps a pass from being written
        // against a foreign domain.
        LinkDomain domain = await _db.Domains.FirstOrDefaultAsync(d => d.Id == domainId, cancellationToken)
            ?? throw new InvalidOperationException("The domain does not exist or does not belong to the tenant in scope.");

        DateTimeOffset now = _timeProvider.GetUtcNow();

        foreach (DomainVerification run in runs)
        {
            if (run.DomainId != domainId)
            {
                throw new ArgumentException("Every run of a pass must belong to the domain of the pass.", nameof(runs));
            }

            Stage(domain, run, now);
        }

        if (failure is not null)
        {
            List<WebhookDelivery> deliveries = await WebhookRepository.PrepareDeliveriesAsync(
                _db,
                domain.TenantId,
                failure.EventType,
                failure.PayloadJson,
                now,
                cancellationToken);

            _db.WebhookDeliveries.AddRange(deliveries);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Reads the recent verification runs of a domain, newest first.</summary>
    /// <param name="domainId">The domain identifier.</param>
    /// <param name="limit">Maximum number of rows.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The runs, or an empty list when the domain is not the tenant's.</returns>
    public async Task<IReadOnlyList<DomainVerification>> GetVerificationHistoryAsync(
        Guid domainId,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        // The join through Domains is what applies the tenant filter to a table that has no tenant
        // column of its own.
        return await _db.DomainVerifications
            .AsNoTracking()
            .Where(v => v.DomainId == domainId
                && _db.Domains.Any(d => d.Id == v.DomainId))
            .OrderByDescending(v => v.CheckedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Builds the runtime view of a host used by the edge and by the interstitial renderer.
    /// </summary>
    /// <param name="host">The host, normalized before the lookup.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The configuration, or <see langword="null"/> when the host is unknown.</returns>
    /// <remarks>
    /// This is one of the places where the repository returns a shared kernel type rather than an
    /// entity: <see cref="DomainRuntimeConfig"/> carries the tenant's consent mode alongside the
    /// domain's override, because the effective mode is the narrower of the two and neither row
    /// alone can answer it.
    /// </remarks>
    public async Task<DomainRuntimeConfig?> GetRuntimeConfigAsync(
        string host,
        CancellationToken cancellationToken)
    {
        if (!HostNormalizer.TryNormalize(host, out string normalized))
        {
            return null;
        }

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "a host maps to exactly one tenant, and the lookup is what discovers which");

        var row = await _db.Domains
            .AsNoTracking()
            .AcrossTenants()
            .Where(d => d.Host == normalized)
            .Join(
                _db.Tenants.AsNoTracking().AcrossTenants(),
                d => d.TenantId,
                t => t.Id,
                (d, t) => new
                {
                    d.Id,
                    d.TenantId,
                    d.Host,
                    d.ConsentModeOverride,
                    d.Branding,
                    d.DefaultOg,
                    d.IsActive,
                    TenantConsentMode = t.ConsentMode,
                })
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return null;
        }

        return new DomainRuntimeConfig
        {
            Id = row.Id,
            TenantId = row.TenantId,
            Host = row.Host,
            TenantConsentMode = ConsentModeText.Parse(row.TenantConsentMode),
            DomainConsentMode = ConsentModeText.ParseOptional(row.ConsentModeOverride),
            InterstitialBrandJson = row.Branding,
            DefaultOg = JsonColumn.ReadOgMeta(row.DefaultOg),
            IsActive = row.IsActive,
        };
    }
}
