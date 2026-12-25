using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Domains;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Kyberware.Control.Features.Tenants;

/// <summary>
/// <c>GET</c>, <c>POST</c>, <c>PATCH</c> and <c>DELETE /api/v1/tenants</c>.
/// </summary>
public static class ManageTenants
{
    /// <summary>Log category of these use cases.</summary>
    private const string LogCategory = "Kyberware.Control.Features.Tenants.ManageTenants";

    /// <summary>Longest tenant name accepted.</summary>
    private const int MaxNameLength = 200;

    /// <summary>Failed cache invalidations in a row after which the remaining ones are given up.</summary>
    private const int MaxFailuresInARow = 3;

    /// <summary>Whether a tenant is the one whose owners administer the instance.</summary>
    private static bool IsOperatorTenant(HttpContext http, Guid id) =>
        http.RequestServices.GetRequiredService<KyberwareInstanceOperator>().IsOperator(id);

    /// <summary>
    /// The refusal for suspending or deleting the operator tenant.
    /// </summary>
    /// <remarks>
    /// Tenant administration is only open to owners of the operator tenant, and a tenant that is not
    /// active cannot authenticate at all. Taking the operator tenant out would therefore leave no
    /// credential able to undo it, short of editing the database.
    /// </remarks>
    private static IResult OperatorTenantIsProtected(string what) =>
        KyberwareProblem.Conflict(
            ProblemCodes.WriteConflict,
            "The operator tenant cannot be " + what + ".",
            "This tenant administers the instance. Name another operator tenant first "
            + "(Kyberware:Control:InstanceTenantId), then repeat the request.");

    /// <summary>The refusal for a slug that a tenant has or had.</summary>
    private static IResult SlugTaken() =>
        KyberwareProblem.Conflict(
            ProblemCodes.Base + "tenant-slug-taken",
            "The tenant slug is already in use.",
            "Tenant slugs are unique across the instance and are never reused, because the audit "
            + "trail refers to them.");

    /// <summary>Most tenants returned in one listing.</summary>
    private const int ListLimit = 500;

    /// <summary>Reads the caller's own tenant.</summary>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="tenants">Tenant storage, scoped to the caller's tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the tenant, or 404 when it has been deactivated.</returns>
    /// <remarks>
    /// Separate from the identifier route on purpose. Reading one's own tenant is an ordinary,
    /// viewer-level operation; reading somebody else's is instance administration, and conflating
    /// them would mean every viewer credential carried a route that could address another tenant.
    /// </remarks>
    public static async Task<IResult> GetOwnAsync(
        HttpContext http,
        TenantRepository tenants,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(tenants);

        KyberwareCaller caller = http.RequireKyberwareCaller();
        Tenant? tenant = await tenants.GetAsync(caller.TenantId, cancellationToken);

        return tenant is null
            ? KyberwareProblem.NotFound("The tenant no longer exists.")
            : TypedResults.Ok(Project(tenant));
    }

    /// <summary>Changes the display name or the consent mode of the caller's own tenant.</summary>
    /// <param name="request">The members to change.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="tenants">Tenant storage, scoped to the caller's tenant.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached configuration of every host of the tenant.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the tenant, or a problem document.</returns>
    /// <remarks>
    /// The role must be <c>owner</c>, and a key with scopes needs <c>tenants:write</c>. The instance operator is
    /// not necessary. The new consent mode can be stricter or wider. It does not change the data that is
    /// already stored, and a domain with a stricter consent mode of its own keeps it. The audit log of the
    /// tenant records the old and the new values. Only the instance operator can change the status, and nobody
    /// can change the slug: a request with a member that is not in the schema is refused with 400, and nothing
    /// is changed.
    /// </remarks>
    public static async Task<IResult> UpdateOwnAsync(
        UpdateOwnTenantRequest request,
        HttpContext http,
        TenantRepository tenants,
        AuditLogWriter audit,
        ILinkCacheInvalidator cache,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        if (!TryReadChange(request.Name, request.ConsentMode, status: null, out TenantChange change, out IResult? failure))
        {
            return failure!;
        }

        Tenant? tenant = await StoreAsync(change, caller, tenants.ChangeOwnAsync, audit, cancellationToken);

        if (tenant is null)
        {
            return KyberwareProblem.NotFound("The tenant no longer exists.");
        }

        await DropCachesAsync(tenant.Id, change, tenants, cache, loggerFactory);

        return TypedResults.Ok(Project(tenant));
    }

    /// <summary>Lists every tenant on the instance.</summary>
    /// <param name="includeDeleted">Whether deactivated tenants are listed too.</param>
    /// <param name="tenants">Tenant storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tenants, oldest first.</returns>
    public static async Task<IResult> ListAsync(
        bool? includeDeleted,
        TenantRepository tenants,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenants);

        IReadOnlyList<Tenant> rows =
            await tenants.ListAsync(includeDeleted ?? false, ListLimit, cancellationToken);

        List<TenantResponse> items = new(rows.Count);

        foreach (Tenant row in rows)
        {
            items.Add(Project(row));
        }

        return TypedResults.Ok(new PagedResponse<TenantResponse>
        {
            Items = items,
            Total = items.Count,
        });
    }

    /// <summary>Reads one tenant.</summary>
    /// <param name="id">The tenant identifier.</param>
    /// <param name="administration">Cross-tenant tenant storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the tenant, or 404.</returns>
    public static async Task<IResult> GetAsync(
        Guid id,
        TenantAdministration administration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(administration);

        Tenant? tenant = await administration.GetAsync(id, includeDeleted: true, cancellationToken);

        return tenant is null
            ? KyberwareProblem.NotFound("There is no tenant with that identifier.")
            : TypedResults.Ok(Project(tenant));
    }

    /// <summary>Provisions a tenant.</summary>
    /// <param name="request">The tenant to create.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="tenants">Tenant storage.</param>
    /// <param name="administration">Cross-tenant tenant storage, for the slug uniqueness check.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="privacyOptions">The privacy options, for default consent mode configuration.</param>
    /// <param name="controlOptions">Control-plane options, for single-tenant self-service limits.</param>
    /// <param name="operatorRegistry">Knows whether an explicit operator tenant is configured.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>201 with the tenant, or a problem document.</returns>
    /// <remarks>
    /// Without a consent mode, the tenant gets the default of the deployment
    /// (<c>Kyberware:Privacy:ConsentMode</c>), which is <c>aggregate_only</c> unless the operator sets
    /// another.
    /// </remarks>
    public static async Task<IResult> CreateAsync(
        CreateTenantRequest request,
        HttpContext http,
        TenantRepository tenants,
        TenantAdministration administration,
        AuditLogWriter audit,
        IOptions<ControlPrivacyOptions> privacyOptions,
        IOptions<KyberwareControlOptions> controlOptions,
        KyberwareInstanceOperator operatorRegistry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(administration);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(privacyOptions);
        ArgumentNullException.ThrowIfNull(controlOptions);
        ArgumentNullException.ThrowIfNull(operatorRegistry);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        if (!operatorRegistry.IsConfigured && controlOptions.Value.AllowTenantSelfService)
        {
            int existingCount = await tenants.CountAsync(includeDeleted: false, cancellationToken);

            if (existingCount >= 1)
            {
                return KyberwareProblem.Conflict(
                    ProblemCodes.Base + "single-tenant-limit",
                    "This instance is restricted to a single tenant.",
                    "Single-tenant self-service mode allows only one active tenant. Configure "
                    + "Kyberware:Control:InstanceTenantId to operate a multi-tenant instance.");
            }
        }

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        if (!SlugPolicy.TryNormalize(request.Slug, out string slug) || slug.Length < SlugPolicy.MinCustomLength)
        {
            errors["slug"] =
            [
                "A tenant slug is at least three characters of letters, digits and hyphens.",
            ];
        }

        string name = request.Name?.Trim() ?? string.Empty;

        if (name.Length == 0 || name.Length > MaxNameLength)
        {
            errors["name"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A display name is required and may be at most {MaxNameLength} characters."),
            ];
        }

        string configuredDefault = privacyOptions.Value.ConsentMode;
        string consentMode = ManageDomains.TryParseConsentMode(configuredDefault, out ConsentMode defaultParsed)
            ? ConsentModeName(defaultParsed)
            : "aggregate_only";

        if (!string.IsNullOrWhiteSpace(request.ConsentMode))
        {
            if (!ManageDomains.TryParseConsentMode(request.ConsentMode, out ConsentMode parsed))
            {
                errors["consent_mode"] = ["The consent mode must be off, aggregate_only or full."];
            }
            else
            {
                consentMode = ConsentModeName(parsed);
            }
        }

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors, "The tenant cannot be provisioned as described.");
        }

        if (await administration.SlugExistsAsync(slug, cancellationToken))
        {
            return SlugTaken();
        }

        Tenant tenant;

        try
        {
            tenant = await audit.RecordAsync(
                token => tenants.CreateAsync(
                    new Tenant
                    {
                        Slug = slug,
                        Name = name,
                        Status = TenantStatuses.Active,
                        ConsentMode = consentMode,
                    },
                    token),
                stored => AdministrativeAudit.Entry(
                    caller,
                    AuditActions.TenantCreated,
                    AuditActions.TenantSubject,
                    stored.Id.ToString(),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["slug"] = stored.Slug,
                        ["consent_mode"] = stored.ConsentMode,
                    }),
                cancellationToken);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another request took the slug after the check above.
            return SlugTaken();
        }

        return TypedResults.Created(
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/tenants/{tenant.Id}"),
            Project(tenant));
    }

    /// <summary>Changes a tenant.</summary>
    /// <param name="id">The tenant identifier.</param>
    /// <param name="request">The fields to change.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="administration">Cross-tenant tenant storage.</param>
    /// <param name="tenants">Tenant storage, used to enumerate domain hosts for cache invalidation.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached configuration of every host of the tenant.</param>
    /// <param name="credentialCache">Drops cached credentials belonging to the updated tenant.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the tenant, or a problem document.</returns>
    /// <remarks>
    /// A consent mode change is recorded with the old and the new value. Tightening takes effect on
    /// the next resolve; widening does not retroactively make already collected data lawful, and the
    /// audit entry is what lets that distinction be reconstructed later.
    /// </remarks>
    public static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateTenantRequest request,
        HttpContext http,
        TenantAdministration administration,
        TenantRepository tenants,
        AuditLogWriter audit,
        ILinkCacheInvalidator cache,
        KyberwareCredentialCache credentialCache,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(administration);
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(credentialCache);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        if (!TryReadChange(request.Name, request.ConsentMode, request.Status, out TenantChange change, out IResult? failure))
        {
            return failure!;
        }

        if (string.Equals(change.Status, TenantStatuses.Suspended, StringComparison.Ordinal) && IsOperatorTenant(http, id))
        {
            return OperatorTenantIsProtected("suspended");
        }

        Tenant? tenant = await StoreAsync(
            change,
            caller,
            (apply, token) => administration.ChangeAsync(id, apply, token),
            audit,
            cancellationToken);

        if (tenant is null)
        {
            return KyberwareProblem.NotFound("There is no tenant with that identifier.");
        }

        // The keys come first. It can take a while to tell the edge nodes about every host, and the keys of a suspended
        // tenant must not work in the meantime.
        if (change.Status is not null)
        {
            await credentialCache.InvalidateTenantAsync(tenant.Id, CancellationToken.None);
        }

        await DropCachesAsync(tenant.Id, change, tenants, cache, loggerFactory);

        return TypedResults.Ok(Project(tenant));
    }

    /// <summary>Deactivates a tenant.</summary>
    /// <param name="id">The tenant identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="tenants">Tenant storage.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached configuration of every host of the tenant.</param>
    /// <param name="credentialCache">Drops cached credentials belonging to the deleted tenant.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204, or 404.</returns>
    /// <remarks>
    /// The row stays. A hard delete would cascade through links, keys and the audit trail, and the
    /// audit trail is the one thing that has to outlive the objects it describes; the soft-delete
    /// filter is what stops the tenant appearing anywhere it should not.
    /// </remarks>
    public static async Task<IResult> DeleteAsync(
        Guid id,
        HttpContext http,
        TenantRepository tenants,
        AuditLogWriter audit,
        ILinkCacheInvalidator cache,
        KyberwareCredentialCache credentialCache,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(credentialCache);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        if (IsOperatorTenant(http, id))
        {
            return OperatorTenantIsProtected("deleted");
        }

        bool deleted = await audit.RecordAsync(
            token => tenants.SoftDeleteAsync(id, token),
            done => done
                ? AdministrativeAudit.Entry(caller, AuditActions.TenantDeleted, AuditActions.TenantSubject, id.ToString())
                : null,
            cancellationToken);

        if (!deleted)
        {
            return KyberwareProblem.NotFound("There is no tenant with that identifier.");
        }

        TenantChange deletion = new(Name: null, ConsentMode: null, TenantStatuses.Deleted);

        // As for a suspension. A repeated call does not find the tenant anymore, so it could not do this later.
        await credentialCache.InvalidateTenantAsync(id, CancellationToken.None);
        await DropCachesAsync(id, deletion, tenants, cache, loggerFactory);

        return TypedResults.NoContent();
    }

    /// <summary>Reads the values that a caller wants to change.</summary>
    /// <param name="name">The display name, or <see langword="null"/> to keep it.</param>
    /// <param name="consentMode">The consent mode, or <see langword="null"/> to keep it.</param>
    /// <param name="status">The status, or <see langword="null"/> to keep it.</param>
    /// <param name="change">The values as they are stored.</param>
    /// <param name="failure">The problem document that names every unusable value.</param>
    /// <returns><see langword="true"/> when every value may be stored.</returns>
    private static bool TryReadChange(
        string? name,
        string? consentMode,
        string? status,
        out TenantChange change,
        out IResult? failure)
    {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        name = name?.Trim();

        if (name is not null && !IsUsableName(name))
        {
            errors["name"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A display name has 1 to {MaxNameLength} characters and no control characters."),
            ];
        }

        if (consentMode is not null)
        {
            if (ManageDomains.TryParseConsentMode(consentMode, out ConsentMode parsed))
            {
                consentMode = ConsentModeName(parsed);
            }
            else
            {
                errors["consent_mode"] = ["The consent mode must be off, aggregate_only or full."];
            }
        }

        if (status is not null)
        {
            if (TenantStatuses.IsSettable(status))
            {
                status = status.Trim().ToLowerInvariant();
            }
            else
            {
                errors["status"] =
                [
                    "The status must be active or suspended. Deletion goes through DELETE, which is "
                    + "the operation the audit trail and the soft-delete filter are written around.",
                ];
            }
        }

        change = new TenantChange(name, consentMode, status);
        failure = errors.Count == 0 ? null : KyberwareProblem.Validation(errors, "The tenant cannot be changed as described.");

        return failure is null;
    }

    /// <summary>Whether a display name can be stored.</summary>
    /// <param name="name">The trimmed name.</param>
    /// <returns><see langword="true"/> for 1 to <see cref="MaxNameLength"/> characters without a control character.</returns>
    /// <remarks>PostgreSQL cannot store U+0000, and no other control character belongs in a name either.</remarks>
    private static bool IsUsableName(string name) =>
        name.Length is > 0 and <= MaxNameLength && !name.Any(char.IsControl);

    /// <summary>Stores a change of a tenant together with its audit entry.</summary>
    /// <param name="change">The values to store.</param>
    /// <param name="caller">The authenticated caller, whose tenant gets the entry.</param>
    /// <param name="store">Locks the row of the tenant and applies the change to it.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored tenant, or <see langword="null"/> when it does not exist.</returns>
    private static Task<Tenant?> StoreAsync(
        TenantChange change,
        KyberwareCaller caller,
        Func<Action<Tenant>, CancellationToken, Task<Tenant?>> store,
        AuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        // Assigned again when the transaction is repeated, because another change can be stored in between.
        Dictionary<string, string> replaced = [];

        return audit.RecordAsync(
            token => store(stored => replaced = change.Apply(stored), token),
            stored => stored is null || replaced.Count == 0
                ? null
                : AdministrativeAudit.Entry(
                    caller,
                    AuditActions.TenantUpdated,
                    AuditActions.TenantSubject,
                    stored.Id.ToString(),
                    new Dictionary<string, string>(replaced, StringComparer.Ordinal) { ["slug"] = stored.Slug }),
            cancellationToken);
    }

    /// <summary>Drops what the edge nodes hold of a tenant after a change that they have to see.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="change">The values that the caller named.</param>
    /// <param name="tenants">Tenant storage, used to enumerate the domain hosts.</param>
    /// <param name="cache">Drops the cached configuration of every host of the tenant.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    /// <returns>A task that completes when every invalidation has been published or given up.</returns>
    /// <remarks>
    /// <para>
    /// The effective consent mode is baked into every cached link snapshot, so a change has to drop them
    /// all. A tightened mode that kept being ignored until the cache expired would be a privacy setting
    /// that does not take effect when it is set. A status change is the same: the edge only resolves the
    /// links of an active tenant, and a suspension that waited for the cache to expire would not be one.
    /// </para>
    /// <para>
    /// The change is stored by now. So a caller that hangs up must not stop this, and a cache that does not
    /// answer must not turn the answer into an error, which would deny the change. It also runs when the
    /// tenant already had the values: the same request once more can reach the caches that the first missed.
    /// </para>
    /// </remarks>
    private static async Task DropCachesAsync(
        Guid tenantId,
        TenantChange change,
        TenantRepository tenants,
        ILinkCacheInvalidator cache,
        ILoggerFactory loggerFactory)
    {
        if (change.ConsentMode is null && change.Status is null)
        {
            return;
        }

        int failed = 0;
        int failuresInARow = 0;
        Exception? failure = null;

        await DropAsync(() => cache.InvalidateTenantAsync(tenantId, CancellationToken.None));

        // One after the other, because an edge node drops messages when too many of them wait for it.
        foreach (string host in await tenants.ListDomainHostsAsync(tenantId, CancellationToken.None))
        {
            await DropAsync(() => cache.InvalidateHostAsync(host, CancellationToken.None));
        }

        if (failure is not null)
        {
            loggerFactory.CreateLogger(LogCategory).LogWarning(
                failure,
                "The change of tenant {TenantId} is stored, but {Failed} cache invalidations failed. Edge nodes can use the old "
                + "values until their cached entries expire.",
                tenantId,
                failed);
        }

        async Task DropAsync(Func<ValueTask> invalidate)
        {
            // Without Valkey, each call takes seconds to fail, and a tenant can have thousands of hosts.
            if (failuresInARow == MaxFailuresInARow)
            {
                failed++;
                return;
            }

            try
            {
                await invalidate();
                failuresInARow = 0;
            }
            catch (Exception exception)
            {
                failure = exception;
                failed++;
                failuresInARow++;
            }
        }
    }

    /// <summary>Projects a stored tenant.</summary>
    /// <param name="tenant">The stored row.</param>
    /// <returns>The representation.</returns>
    private static TenantResponse Project(Tenant tenant) => new()
    {
        Id = tenant.Id,
        Slug = tenant.Slug,
        Name = tenant.Name,
        Status = tenant.Status,
        ConsentMode = tenant.ConsentMode,
        CreatedAt = tenant.CreatedAt,
    };

    /// <summary>Renders a consent mode as the name stored and returned.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>The name.</returns>
    private static string ConsentModeName(ConsentMode mode) => mode switch
    {
        ConsentMode.Full => "full",
        ConsentMode.AggregateOnly => "aggregate_only",
        _ => "off",
    };

    /// <summary>The values that a caller wants to change, as they are stored.</summary>
    /// <param name="Name">The display name, or <see langword="null"/> to keep it.</param>
    /// <param name="ConsentMode">The consent mode, or <see langword="null"/> to keep it.</param>
    /// <param name="Status">The status, or <see langword="null"/> to keep it.</param>
    private sealed record TenantChange(string? Name, string? ConsentMode, string? Status)
    {
        /// <summary>Sets every value that differs from the stored one.</summary>
        /// <param name="stored">The row of the tenant.</param>
        /// <returns>
        /// The old and the new value of each changed column, for the audit trail: <c>name_from</c>, <c>name_to</c>
        /// and so on.
        /// </returns>
        public Dictionary<string, string> Apply(Tenant stored)
        {
            Dictionary<string, string> replaced = new(StringComparer.Ordinal);

            stored.Name = Replace("name", stored.Name, Name);
            stored.ConsentMode = Replace("consent_mode", stored.ConsentMode, ConsentMode);
            stored.Status = Replace("status", stored.Status, Status);

            return replaced;

            string Replace(string column, string from, string? to)
            {
                if (to is null || string.Equals(from, to, StringComparison.Ordinal))
                {
                    return from;
                }

                replaced[column + "_from"] = from;
                replaced[column + "_to"] = to;

                return to;
            }
        }
    }
}
