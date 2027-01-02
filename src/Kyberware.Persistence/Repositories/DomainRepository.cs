using Kyberware.Domain.Ports;
using Kyberware.Domain.Primitives;
using Kyberware.Persistence.Internal;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes link domains and their verification history.
/// </summary>
public sealed class DomainRepository
{
    /// <summary>The order of the domains: by host.</summary>
    public static readonly PageOrder<LinkDomain> Order = PageOrder.Ascending("domains", (LinkDomain d) => d.Host);

    /// <summary>The order of the verification runs of a domain: newest first.</summary>
    public static readonly PageOrder<DomainVerification> VerificationOrder =
        PageOrder.Descending("domain-verifications", (DomainVerification v) => v.CheckedAt, v => v.Id);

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
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domains, ordered by host.</returns>
    public Task<PagedResponse<LinkDomain>> ListAsync(PageRequest page, CancellationToken cancellationToken) =>
        _db.Domains.AsNoTracking().ToPageAsync(Order, page, cancellationToken);

    /// <summary>Reads the hosts of some domains of the tenant in scope.</summary>
    /// <param name="ids">The domain identifiers.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The host of each domain that the tenant has.</returns>
    public Task<Dictionary<Guid, string>> GetHostsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        _db.Domains
            .AsNoTracking()
            .Where(d => ids.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.Host, cancellationToken);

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

    /// <summary>Changes a domain of the tenant in scope, as it is stored at this moment.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="change">Changes the domain, or returns <see langword="false"/> to leave it as it is.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The changed domain, or <see langword="null"/> when nothing was changed.</returns>
    /// <remarks>
    /// The caller read the domain some time ago, and a verification asks DNS in the meantime. To store that copy would
    /// undo what others changed since then, for example a tightened consent mode.
    /// </remarks>
    public Task<LinkDomain?> ChangeAsync(Guid id, Func<LinkDomain, bool> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        return _db.InTransactionAsync(
            async token =>
            {
                LinkDomain? domain = await _db.Domains
                    .FromSql($"SELECT * FROM domains WHERE tenant_id = {_db.TenantFilterValue} AND id = {id} FOR UPDATE")
                    .FirstOrDefaultAsync(token);

                if (domain is null || !change(domain))
                {
                    return null;
                }

                await _db.SaveChangesAsync(token);

                return domain;
            },
            cancellationToken);
    }

    /// <summary>Removes a domain of the tenant in scope.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a row was removed.</returns>
    /// <remarks>The lock lets the second of two deletions wait, so it finds no domain anymore and does not fail.</remarks>
    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        LinkDomain? domain = await _db.Domains
            .FromSql($"SELECT * FROM domains WHERE tenant_id = {_db.TenantFilterValue} AND id = {id} FOR UPDATE")
            .FirstOrDefaultAsync(cancellationToken);
        if (domain is null)
        {
            return false;
        }

        _db.Domains.Remove(domain);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Takes <paramref name="host"/> from a domain of another tenant, so that the owner of the host is not locked out.
    /// The ownership of the domain was never verified.
    /// </summary>
    /// <param name="host">Normalized domain host.</param>
    /// <param name="proven">Whether the DNS record of the host names the tenant in scope.</param>
    /// <param name="registeredBefore">
    /// Without the DNS record, the domain must be older than this. <see langword="null"/> when only the record can take a host.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domain that lost the host, or <see langword="null"/> when no domain did.</returns>
    /// <remarks>
    /// <para>
    /// Without the DNS record, only an empty claim that is switched off loses its host. A domain with a link, an
    /// application or a counted click can have served before the operator asked for a proof. Its tenant can have switched
    /// it off only for a while.
    /// </para>
    /// <para>
    /// With the DNS record, an active domain loses its host too, because it can be active without a proof. One thing holds
    /// the host back: a quarantined link on a domain that visitors used. A second tenant could otherwise make the same
    /// short URL again, and the decision of the operator would have no effect. A bad link on a claim that never served
    /// does not count, or anybody could lock the owner out with it.
    /// </para>
    /// <para>
    /// The other tenant keeps its domain and the links. The new host never resolves (RFC 2606), thus the domain is switched
    /// off, and it cannot stay the default for new links. The host is random, so nobody can register it first and block the
    /// takeover.
    /// </para>
    /// </remarks>
    public async Task<LinkDomain?> TakeHostOfUnverifiedDomainAsync(
        string host,
        bool proven,
        DateTimeOffset? registeredBefore,
        CancellationToken cancellationToken)
    {
        if (!HostNormalizer.TryNormalize(host, out string normalized))
        {
            return null;
        }

        Guid tenantId = _db.TenantFilterValue;

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "taking the host of another tenant's unverified domain so that the owner of the host is not locked out");

        return await _db.InTransactionAsync(
            async token =>
            {
                // The lock waits for a proof or a new link that is being stored, and holds back the next one. The state
                // is compared here and not in the query, because PostgreSQL can do that before it has the lock.
                LinkDomain? former = await _db.Domains
                    .FromSql($"SELECT * FROM domains WHERE host = {normalized}::citext FOR UPDATE")
                    .AcrossTenants()
                    .AsNoTracking()
                    .SingleOrDefaultAsync(token);

                if (former is null
                    || former.TenantId == tenantId
                    || former.OwnershipVerifiedAt is not null
                    || await HasUsedQuarantinedLinkAsync(former, token)
                    || (!proven && (former.IsActive
                        || registeredBefore is null
                        || former.CreatedAt >= registeredBefore
                        || former.FirstClickAt is not null
                        || await IsInUseAsync(former.Id, token))))
                {
                    return null;
                }

                former.Host = $"{Guid.NewGuid()}.invalid";
                former.IsDefault = false;
                former.IsActive = false;
                _ = await _db.Domains
                    .AcrossTenants()
                    .Where(d => d.Id == former.Id)
                    .ExecuteUpdateAsync(
                        d => d
                            .SetProperty(x => x.Host, former.Host)
                            .SetProperty(x => x.IsDefault, false)
                            .SetProperty(x => x.IsActive, false),
                        token);

                return former;
            },
            cancellationToken);
    }

    /// <summary>Whether a link of the domain is in quarantine now, and visitors used the domain.</summary>
    /// <remarks>
    /// Only the edge node stores clicks, and it finds a link only while the domain is active. The mark of the first
    /// click stays when the click events are deleted. Until the rollup worker counts a click, the event itself decides,
    /// and the ClickHouse provider has no rollups, so there it always does.
    /// </remarks>
    private Task<bool> HasUsedQuarantinedLinkAsync(LinkDomain domain, CancellationToken cancellationToken) =>
        _db.Database
            .SqlQuery<bool>(
                $"""
                 SELECT EXISTS (
                     SELECT 1
                     FROM links l
                     WHERE l.domain_id = {domain.Id}
                       AND l.quarantined_at IS NOT NULL
                       AND ({domain.FirstClickAt is not null}
                            OR EXISTS (SELECT 1 FROM click_events c WHERE c.link_id = l.id))
                 ) AS "Value"
                 """)
            .SingleAsync(cancellationToken);

    /// <summary>Whether a domain of any tenant has a link, also a quarantined one, or an application.</summary>
    private async Task<bool> IsInUseAsync(Guid domainId, CancellationToken cancellationToken) =>
        await _db.Links.AcrossTenants().IncludeSoftDeleted().AnyAsync(l => l.DomainId == domainId, cancellationToken)
        || await _db.AppDomains.AnyAsync(a => a.DomainId == domainId, cancellationToken);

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
    /// <param name="host">The host that was checked.</param>
    /// <param name="runs">One row per check of the pass.</param>
    /// <param name="failure">The <c>domain.verification_failed</c> event, or <see langword="null"/>
    /// when the pass succeeded.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> when the domain lost the host during the pass. Then nothing is recorded.</returns>
    /// <exception cref="ArgumentException">A run belongs to another domain.</exception>
    /// <remarks>
    /// One transaction: the check rows, the domain's status and the outbox rows of the failure event commit together or not
    /// at all. The lock holds back a takeover of the host (<see cref="TakeHostOfUnverifiedDomainAsync"/>).
    /// </remarks>
    public Task<bool> RecordVerificationRunAsync(
        Guid domainId,
        string host,
        IReadOnlyList<DomainVerification> runs,
        OutboxEvent? failure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runs);

        return _db.InTransactionAsync(
            async token =>
            {
                // Load through the tenant filter: this is the check that keeps a pass from being written
                // against a foreign domain.
                LinkDomain domain = await _db.Domains
                    .FromSql($"SELECT * FROM domains WHERE tenant_id = {_db.TenantFilterValue} AND id = {domainId} FOR UPDATE")
                    .FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("The domain does not exist or does not belong to the tenant in scope.");

                if (!string.Equals(domain.Host, host, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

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
                        token);

                    _db.WebhookDeliveries.AddRange(deliveries);
                }

                await _db.SaveChangesAsync(token);

                return true;
            },
            cancellationToken);
    }

    /// <summary>Reads the recent verification runs of a domain, newest first.</summary>
    /// <param name="domainId">The domain identifier.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The runs, or an empty list when the domain is not the tenant's.</returns>
    public Task<PagedResponse<DomainVerification>> GetVerificationHistoryAsync(
        Guid domainId,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        // The join through Domains is what applies the tenant filter to a table that has no tenant
        // column of its own.
        return _db.DomainVerifications
            .AsNoTracking()
            .Where(v => v.DomainId == domainId
                && _db.Domains.Any(d => d.Id == v.DomainId))
            .ToPageAsync(VerificationOrder, page, cancellationToken);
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
