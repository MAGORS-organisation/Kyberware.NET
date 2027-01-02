using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Npgsql;

namespace Kyberware.Control.Features.Domains;

/// <summary>
/// <c>GET</c>, <c>POST</c>, <c>PATCH</c> and <c>DELETE /api/v1/domains</c>.
/// </summary>
/// <remarks>
/// A domain cannot be renamed. Every short URL already in circulation names the host, so a rename
/// would break all of them at once, and the association files on the old host would keep claiming an
/// application that no longer serves it. Moving to a new host is register-and-retire, which is also
/// the only sequence in which both hosts stay correct throughout. The one exception is an unverified
/// domain that loses its host to another tenant.
/// </remarks>
public static class ManageDomains
{
    /// <summary>PostgreSQL SQLSTATE for a unique violation.</summary>
    private const string UniqueViolation = "23505";

    /// <summary>What the audit trail says in place of a consent mode when a domain has none of its own.</summary>
    private const string NoOverride = "none";

    /// <summary>Lists the tenant's domains.</summary>
    /// <param name="page">Which page.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="ownership">DNS TXT challenge generator.</param>
    /// <param name="rule">Decides whether a domain needs the DNS proof.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domains, ordered by host.</returns>
    public static async Task<IResult> ListAsync(
        [AsParameters] PageQuery page,
        DomainRepository domains,
        DomainOwnershipVerifier ownership,
        DomainOwnershipRule rule,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(rule);

        bool includeTxt = await rule.IsProofRequiredAsync(cancellationToken);
        PagedResponse<LinkDomain> rows = await domains.ListAsync(page.Request, cancellationToken);

        return TypedResults.Ok(rows.Map(row => Project(row, includeTxt ? ownership : null)));
    }

    /// <summary>Reads one domain.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="ownership">DNS TXT challenge generator.</param>
    /// <param name="rule">Decides whether a domain needs the DNS proof.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the domain, or 404.</returns>
    public static async Task<IResult> GetAsync(
        Guid id,
        DomainRepository domains,
        DomainOwnershipVerifier ownership,
        DomainOwnershipRule rule,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(rule);

        LinkDomain? domain = await domains.GetAsync(id, cancellationToken);

        return domain is null
            ? KyberwareProblem.NotFound("There is no domain with that identifier.")
            : TypedResults.Ok(Project(domain, await rule.IsProofRequiredAsync(cancellationToken) ? ownership : null));
    }

    /// <summary>Registers a domain.</summary>
    /// <param name="request">The host to register.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="tenants">Tenant storage, read for the consent mode the override may not widen.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops any cached configuration the edge holds for the host.</param>
    /// <param name="ownership">DNS TXT challenge generator.</param>
    /// <param name="rule">Decides whether a domain needs the DNS proof.</param>
    /// <param name="controlOptions">Control-plane options.</param>
    /// <param name="tenantContext">Enters the trail of the tenant whose domain loses the host.</param>
    /// <param name="clock">Time provider.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>201 with the domain, or a problem document.</returns>
    public static async Task<IResult> CreateAsync(
        CreateDomainRequest request,
        HttpContext http,
        DomainRepository domains,
        TenantRepository tenants,
        AuditLogWriter audit,
        EdgeCaches cache,
        DomainOwnershipVerifier ownership,
        DomainOwnershipRule rule,
        IOptions<KyberwareControlOptions> controlOptions,
        ITenantContext tenantContext,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(controlOptions);
        ArgumentNullException.ThrowIfNull(tenantContext);
        ArgumentNullException.ThrowIfNull(clock);

        bool requireOwnership = await rule.IsProofRequiredAsync(cancellationToken);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        if (!HostNormalizer.TryNormalize(request.Host, out string host))
        {
            return KyberwareProblem.Validation(
                "host",
                "The host is not a usable domain name. Register a host such as link.customer.example.");
        }

        Tenant? tenant = await tenants.GetAsync(caller.TenantId, cancellationToken);

        if (tenant is null)
        {
            return KyberwareProblem.NotFound("The tenant no longer exists.");
        }

        if (!TryReadConsentOverride(
                request.ConsentModeOverride,
                tenant.ConsentMode,
                out string? consentOverride,
                out IResult? consentFailure))
        {
            return consentFailure!;
        }

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);
        ControlJson.ValidateOgMeta(request.DefaultOg, "default_og", errors);

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors);
        }

        LinkDomain domain = new()
        {
            TenantId = caller.TenantId,
            Host = host,
            IsDefault = request.IsDefault,
            ConsentModeOverride = consentOverride,
            DefaultOg = ControlJson.WriteOgMeta(request.DefaultOg),
            IsActive = !requireOwnership,
        };

        try
        {
            await audit.RecordAsync(
                token => domains.AddAsync(domain, token),
                stored => Describe(caller, AuditActions.DomainCreated, stored),
                cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            bool reclaimed = false;
            bool proven = false;
            if (await domains.FindByHostAsync(host, cancellationToken) is null)
            {
                // Between two tenants the DNS record of the host decides, also when the operator asks for no proof. Without
                // it, anybody could take the host of a domain that its tenant has only switched off.
                proven = await ownership.VerifyAsync(domain, cancellationToken);
                DateTimeOffset? cutoff = requireOwnership
                    ? clock.GetUtcNow().AddHours(-controlOptions.Value.UnverifiedDomainTtlHours)
                    : null;
                try
                {
                    // One transaction: the other domain loses the host only if the new registration gets it.
                    reclaimed = await audit.RecordAsync(
                        async token =>
                        {
                            if (await domains.TakeHostOfUnverifiedDomainAsync(host, proven, cutoff, token) is not { } former)
                            {
                                return false;
                            }

                            await RecordLostHostAsync(former, host, proven, tenantContext, audit, token);
                            await domains.AddAsync(domain, token);
                            return true;
                        },
                        done => done ? Describe(caller, AuditActions.DomainCreated, domain) : null,
                        cancellationToken);
                }
                catch (DbUpdateException second) when (IsUniqueViolation(second))
                {
                    reclaimed = false;
                }
            }

            if (!reclaimed)
            {
                // The host is taken. The answer says so without saying by whom: which tenant holds a host
                // is not the caller's business, and a message that revealed it would be a disclosure
                // dressed up as a validation error.
                string detail = "That host is already registered on this instance. A host serves exactly one tenant.";
                Dictionary<string, object?>? record = null;

                if (await domains.FindByHostAsync(host, cancellationToken) is null)
                {
                    detail += proven
                        ? " The DNS TXT record of the host names your tenant, but the other domain keeps the host: its "
                            + "ownership was verified, or visitors used it and one of its links is in "
                            + "quarantine. Ask the operator of this instance."
                        : $" If you own the host, publish a DNS TXT record at {DomainOwnershipVerifier.GetTxtHost(host)} "
                            + $"with value '{ownership.GetExpectedTxtValue(caller.TenantId, host)}' and register the host "
                            + "again. DNS changes can take minutes, sometimes hours, and a check made before the record "
                            + "existed can be remembered for up to an hour.";

                    // The same record for clients, which must not have to read the sentence. A domain has these members too.
                    if (!proven)
                    {
                        record = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            [ProblemMembers.OwnershipTxtHost] = DomainOwnershipVerifier.GetTxtHost(host),
                            [ProblemMembers.OwnershipTxtValue] = ownership.GetExpectedTxtValue(caller.TenantId, host),
                        };
                    }
                }

                return KyberwareProblem.Create(
                    StatusCodes.Status409Conflict,
                    ProblemCodes.DomainTaken,
                    "The host is already registered.",
                    detail,
                    record);
            }
        }

        await cache.DropHostAsync(host);

        return TypedResults.Created(
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/domains/{domain.Id}"),
            Project(domain, requireOwnership ? ownership : null));
    }

    /// <summary>Changes a domain.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="request">The fields to change.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="tenants">Tenant storage, read for the consent mode the override may not widen.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached configuration the edge holds for the host.</param>
    /// <param name="ownership">DNS TXT challenge generator.</param>
    /// <param name="rule">Decides whether a domain needs the DNS proof.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the domain, or a problem document.</returns>
    public static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateDomainRequest request,
        HttpContext http,
        DomainRepository domains,
        TenantRepository tenants,
        AuditLogWriter audit,
        EdgeCaches cache,
        DomainOwnershipVerifier ownership,
        DomainOwnershipRule rule,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(rule);

        bool requireOwnership = await rule.IsProofRequiredAsync(cancellationToken);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        LinkDomain? domain = await domains.GetAsync(id, cancellationToken);

        if (domain is null)
        {
            return KyberwareProblem.NotFound("There is no domain with that identifier.");
        }

        string? storedOverride = null;

        if (request.ConsentModeOverride.IsGiven)
        {
            Tenant? tenant = await tenants.GetAsync(caller.TenantId, cancellationToken);

            if (tenant is null)
            {
                return KyberwareProblem.NotFound("The tenant no longer exists.");
            }

            if (!TryReadConsentOverride(
                    request.ConsentModeOverride.Value,
                    tenant.ConsentMode,
                    out string? consentOverride,
                    out IResult? consentFailure))
            {
                return consentFailure!;
            }

            storedOverride = consentOverride;
        }

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);
        ControlJson.ValidateOgMeta(request.DefaultOg.Value, "default_og", errors);

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors);
        }

        // Assigned again when the transaction is repeated, because another change can be stored in between.
        Dictionary<string, string> details = [];
        LinkDomain? unproven = null;

        domain = await audit.RecordAsync(
            token => domains.ChangeAsync(id, Apply, token),
            changed => changed is null
                ? null
                : Describe(caller, AuditActions.DomainUpdated, changed, details),
            cancellationToken);

        if (unproven is not null)
        {
            return KyberwareProblem.Conflict(
                ProblemCodes.DomainNotVerified,
                "Domain ownership has not been verified.",
                $"Publish a DNS TXT record at {DomainOwnershipVerifier.GetTxtHost(unproven.Host)} "
                + $"with value '{ownership.GetExpectedTxtValue(unproven.TenantId, unproven.Host)}' "
                + $"and call POST /api/v1/domains/{unproven.Id}/verify-ownership before activating.");
        }

        if (domain is null)
        {
            return KyberwareProblem.NotFound("There is no domain with that identifier.");
        }

        // Consent, branding and Open Graph defaults all live in the cached domain configuration, so
        // any of them changing has to drop it — otherwise a tightened consent mode would keep being
        // ignored for as long as the entry lives.
        await cache.DropHostAsync(domain.Host);

        return TypedResults.Ok(Project(domain, requireOwnership ? ownership : null));

        bool Apply(LinkDomain stored)
        {
            // Decided under the lock of the row. A request that repeats the state of an active domain switches nothing on.
            unproven = requireOwnership && request.IsActive.Value && !stored.IsActive && stored.OwnershipVerifiedAt is null
                ? stored
                : null;

            if (unproven is not null)
            {
                return false;
            }

            string? before = stored.ConsentModeOverride;
            stored.ConsentModeOverride = request.ConsentModeOverride.IsGiven ? storedOverride : before;

            details = new Dictionary<string, string>(StringComparer.Ordinal) { ["fields"] = AdministrativeAudit.Fields(request) };

            if (stored.ConsentModeOverride != before)
            {
                // Without an override, the consent mode of the tenant applies, and it can be a wider one.
                details["consent_mode_override_from"] = before ?? NoOverride;
                details["consent_mode_override_to"] = stored.ConsentModeOverride ?? NoOverride;
            }

            stored.IsDefault = request.IsDefault.Or(stored.IsDefault);
            stored.IsActive = request.IsActive.Or(stored.IsActive);
            stored.DefaultOg = request.DefaultOg.IsGiven ? ControlJson.WriteOgMeta(request.DefaultOg.Value) : stored.DefaultOg;

            return true;
        }
    }

    /// <summary>Removes a domain.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached configuration the edge holds for the host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204, 404, or 409 when links still hang off the domain.</returns>
    public static async Task<IResult> DeleteAsync(
        Guid id,
        HttpContext http,
        DomainRepository domains,
        AuditLogWriter audit,
        EdgeCaches cache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        LinkDomain? domain = await domains.GetAsync(id, cancellationToken);

        if (domain is null)
        {
            return KyberwareProblem.NotFound("There is no domain with that identifier.");
        }

        try
        {
            bool removed = await audit.RecordAsync(
                token => domains.RemoveAsync(id, token),
                done => done ? Describe(caller, AuditActions.DomainDeleted, domain) : null,
                cancellationToken);

            if (!removed)
            {
                return KyberwareProblem.NotFound("There is no domain with that identifier.");
            }
        }
        catch (DbUpdateException exception) when (IsForeignKeyViolation(exception))
        {
            // Links still point at it. Deleting the domain would orphan short URLs that are in
            // circulation, so the operator is told to deal with the links first rather than having
            // them silently removed.
            return KyberwareProblem.Conflict(
                ProblemCodes.DomainInUse,
                "The domain still serves links.",
                "Delete or move the links on this host before removing it. Short URLs already in "
                + "circulation would otherwise stop resolving with no trace of why.");
        }

        await cache.DropHostAsync(domain.Host);

        return TypedResults.NoContent();
    }

    /// <summary>Describes a write of a domain for the audit trail.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="action">What was done, from <see cref="AuditActions"/>.</param>
    /// <param name="domain">The stored row.</param>
    /// <param name="details">What else the entry has.</param>
    /// <returns>The entry.</returns>
    internal static AuditLogEntry Describe(
        KyberwareCaller caller,
        string action,
        LinkDomain domain,
        Dictionary<string, string>? details = null) =>
        AdministrativeAudit.Entry(
            caller,
            action,
            AuditActions.DomainSubject,
            domain.Id.ToString(),
            new Dictionary<string, string>(details ?? [], StringComparer.Ordinal) { ["host"] = domain.Host });

    /// <summary>
    /// Tells the other tenant, in its own trail, why its domain has another host now. The entry does not say who has
    /// the host.
    /// </summary>
    private static async Task RecordLostHostAsync(
        LinkDomain former,
        string host,
        bool proven,
        ITenantContext tenantContext,
        AuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        using (tenantContext.BeginScope(former.TenantId))
        {
            _ = await audit.RecordAsync(
                _ => Task.FromResult(former),
                lost => AdministrativeAudit.Entry(
                    RequestActor.System,
                    AuditActions.DomainUpdated,
                    AuditActions.DomainSubject,
                    lost.Id.ToString(),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["host"] = host,
                        ["new_host"] = lost.Host,
                        ["reason"] = proven ? "proven_by_other_tenant" : "claim_expired",
                    }),
                cancellationToken);
        }
    }

    /// <summary>Projects a stored domain.</summary>
    /// <param name="domain">The stored row.</param>
    /// <param name="ownership">Optional DNS TXT challenge generator when ownership verification is enabled.</param>
    /// <returns>The representation.</returns>
    internal static DomainResponse Project(LinkDomain domain, DomainOwnershipVerifier? ownership = null) => new()
    {
        Id = domain.Id,
        TenantId = domain.TenantId,
        Host = domain.Host,
        IsDefault = domain.IsDefault,
        IsActive = domain.IsActive,
        TlsStatus = domain.TlsStatus,
        AasaStatus = domain.AasaStatus,
        AssetlinksStatus = domain.AssetlinksStatus,
        LastVerifiedAt = domain.LastVerifiedAt,
        ConsentModeOverride = domain.ConsentModeOverride,
        DefaultOg = ControlJson.ReadOgMeta(domain.DefaultOg),
        OwnershipVerifiedAt = domain.OwnershipVerifiedAt,
        OwnershipTxtHost = ownership is null ? null : DomainOwnershipVerifier.GetTxtHost(domain.Host),
        OwnershipTxtValue = ownership is null ? null : ownership.GetExpectedTxtValue(domain.TenantId, domain.Host),
        CreatedAt = domain.CreatedAt,
    };

    /// <summary>
    /// Reads the consent mode override, refusing one that would widen the tenant's setting.
    /// </summary>
    /// <param name="requested">The value supplied; <see langword="null"/> and an empty string clear the override.</param>
    /// <param name="tenantMode">The tenant's stored consent mode.</param>
    /// <param name="stored">The value to store, or <see langword="null"/> for no override.</param>
    /// <param name="failure">The problem document when the value is unusable.</param>
    /// <returns><see langword="true"/> when the value may be stored.</returns>
    /// <remarks>
    /// A domain may only narrow what the tenant allows. Letting it widen would mean a per-host escape
    /// hatch from the tenant's own privacy decision, and the effective mode the consent gate computes
    /// is the narrower of the two anyway — so an override that claimed to widen would be silently
    /// ignored at resolve time, which is worse than being refused here.
    /// </remarks>
    private static bool TryReadConsentOverride(
        string? requested,
        string tenantMode,
        out string? stored,
        out IResult? failure)
    {
        stored = null;
        failure = null;

        if (requested is null || requested.Length == 0)
        {
            return true;
        }

        if (!TryParseConsentMode(requested, out ConsentMode mode))
        {
            failure = KyberwareProblem.Validation(
                "consent_mode_override",
                "The consent mode must be off, aggregate_only or full.");

            return false;
        }

        if (!TryParseConsentMode(tenantMode, out ConsentMode tenant))
        {
            tenant = ConsentMode.Off;
        }

        if (mode > tenant)
        {
            failure = KyberwareProblem.Validation(
                "consent_mode_override",
                "A domain override may only tighten the tenant's consent mode, never widen it.");

            return false;
        }

        stored = requested.Trim().ToLowerInvariant();
        return true;
    }

    /// <summary>Reads a consent mode name.</summary>
    /// <param name="value">The name.</param>
    /// <param name="mode">The mode.</param>
    /// <returns><see langword="true"/> when the name is recognised.</returns>
    internal static bool TryParseConsentMode(string? value, out ConsentMode mode)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "off":
                mode = ConsentMode.Off;
                return true;
            case "aggregate_only":
                mode = ConsentMode.AggregateOnly;
                return true;
            case "full":
                mode = ConsentMode.Full;
                return true;
            default:
                mode = ConsentMode.Off;
                return false;
        }
    }

    /// <summary>Tells a unique violation from any other write failure.</summary>
    /// <param name="exception">The failure reported by EF Core.</param>
    /// <returns><see langword="true"/> when the failure is a unique violation.</returns>
    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres
        && string.Equals(postgres.SqlState, UniqueViolation, StringComparison.Ordinal);

    /// <summary>Tells a foreign key violation from any other write failure.</summary>
    /// <param name="exception">The failure reported by EF Core.</param>
    /// <returns><see langword="true"/> when rows still reference the domain.</returns>
    /// <remarks>
    /// PostgreSQL reports a constraint declared <c>ON DELETE RESTRICT</c>, which is how
    /// <c>fk_links_domain</c> is declared, as <c>23001</c> (<c>restrict_violation</c>), and only a
    /// <c>NO ACTION</c> constraint as <c>23503</c> (<c>foreign_key_violation</c>). Matching one of
    /// the two turned the documented 409 into a 500.
    /// </remarks>
    private static bool IsForeignKeyViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres
        && (string.Equals(postgres.SqlState, "23503", StringComparison.Ordinal)
            || string.Equals(postgres.SqlState, "23001", StringComparison.Ordinal));
}
