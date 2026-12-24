using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;

using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Domains;

/// <summary>
/// <c>POST /api/v1/domains/{id}/verify</c> and <c>GET /api/v1/domains/{id}/verifications</c>.
/// </summary>
public static class VerifyDomain
{
    /// <summary>How many historical runs one request may read.</summary>
    private const int HistoryLimit = 50;

    /// <summary>Verifies DNS TXT ownership (<c>_kyberware-verify.&lt;host&gt;</c>) and activates the domain.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="ownership">DNS TXT ownership verifier.</param>
    /// <param name="audit">Administrative audit trail.</param>
    /// <param name="cache">Drops any cached domain config the edge holds.</param>
    /// <param name="clock">Time provider.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Verification result or 404.</returns>
    public static async Task<IResult> VerifyOwnershipAsync(
        Guid id,
        HttpContext http,
        DomainRepository domains,
        DomainOwnershipVerifier ownership,
        AuditLogWriter audit,
        ILinkCacheInvalidator cache,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(clock);

        KyberwareCaller caller = http.RequireKyberwareCaller();
        LinkDomain? domain = await domains.GetAsync(id, cancellationToken);
        if (domain is null)
        {
            return KyberwareProblem.NotFound("There is no domain with that identifier.");
        }

        DateTimeOffset checkedAt = clock.GetUtcNow();
        bool matched = await ownership.VerifyAsync(domain, cancellationToken)
            && await StoreProofAsync(domain, checkedAt, caller, domains, audit, cache, cancellationToken);

        // The domain can have lost its host while DNS was asked. The answer is about the domain as it is now.
        domain = await domains.GetAsync(id, cancellationToken);
        if (domain is null)
        {
            return KyberwareProblem.NotFound("There is no domain with that identifier.");
        }

        string txtHost = DomainOwnershipVerifier.GetTxtHost(domain.Host);

        VerificationCheckResult check = matched
            ? new VerificationCheckResult
            {
                Kind = "ownership",
                Status = DomainVerificationService.OkStatus,
                Detail = $"DNS TXT record verified at {txtHost}.",
            }
            : new VerificationCheckResult
            {
                Kind = "ownership",
                Status = DomainVerificationService.FailedStatus,
                Codes = ["dns.txt_mismatch"],
                Detail = $"Expected TXT record at {txtHost} with value '{ownership.GetExpectedTxtValue(domain.TenantId, domain.Host)}'.",
            };

        return TypedResults.Ok(new DomainVerificationResponse
        {
            DomainId = domain.Id,
            Host = domain.Host,
            Ok = matched,
            CheckedAt = checkedAt,
            Checks = [check],
        });
    }

    /// <summary>Runs every association check against a domain and records the outcome.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="verifier">The verification service.</param>
    /// <param name="ownership">DNS TXT ownership verifier.</param>
    /// <param name="controlOptions">Control-plane options.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cache">Drops the cached association files the edge serves for the host.</param>
    /// <param name="clock">Time provider.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the result, or 404 when there is no such domain.</returns>
    /// <remarks>
    /// The response carries the seven-day propagation notice whether the run passed or failed. An
    /// operator who fixes an association file, sees a green tick, tests on a device that still holds
    /// the cached copy and concludes the fix did not work is the failure this notice exists to
    /// prevent.
    /// </remarks>
    public static async Task<IResult> HandleAsync(
        Guid id,
        HttpContext http,
        DomainRepository domains,
        DomainVerificationService verifier,
        DomainOwnershipVerifier ownership,
        IOptions<KyberwareControlOptions> controlOptions,
        AuditLogWriter audit,
        ILinkCacheInvalidator cache,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(controlOptions);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(clock);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        LinkDomain? domain = await domains.GetAsync(id, cancellationToken);

        if (domain is null)
        {
            return KyberwareProblem.NotFound("There is no domain with that identifier.");
        }

        if (controlOptions.Value.RequireDomainOwnershipVerification
            && domain.OwnershipVerifiedAt is null
            && await ownership.VerifyAsync(domain, cancellationToken))
        {
            // An entry of its own. The one about the checks comes after they have run over the network,
            // and the domain is already active then.
            _ = await StoreProofAsync(domain, clock.GetUtcNow(), caller, domains, audit, cache, cancellationToken);
        }

        // DNS and the checks take time, and the domain can lose its host meanwhile. The checks then run again, for the
        // host that it has now. That one ends with .invalid and stays.
        while (await domains.GetAsync(id, cancellationToken) is { } current)
        {
            DomainVerificationRun run = await verifier.VerifyAsync(current, cancellationToken);

            if (!await StoreRunAsync(current, run, caller, domains, audit, cancellationToken))
            {
                continue;
            }

            // The edge caches the generated association files per host. A verification run is the moment
            // the operator expects the engine's own files to be regenerated, so the cached copies go
            // (they must be invalidated within fifteen minutes, and immediately is within fifteen minutes).
            await cache.InvalidateHostAsync(current.Host, cancellationToken);

            return TypedResults.Ok(run.Response);
        }

        return KyberwareProblem.NotFound("There is no domain with that identifier.");
    }

    /// <summary>
    /// Stores the proof of ownership and activates the domain, unless it lost the host while DNS was asked.
    /// </summary>
    /// <returns><see langword="true"/> when the domain is active now.</returns>
    private static async Task<bool> StoreProofAsync(
        LinkDomain domain,
        DateTimeOffset provenAt,
        KyberwareCaller caller,
        DomainRepository domains,
        AuditLogWriter audit,
        ILinkCacheInvalidator cache,
        CancellationToken cancellationToken)
    {
        LinkDomain? proven = await audit.RecordAsync(
            token => domains.ChangeAsync(
                domain.Id,
                stored =>
                {
                    if (!HasHostOf(stored, domain))
                    {
                        return false;
                    }

                    stored.OwnershipVerifiedAt ??= provenAt;
                    stored.IsActive = true;

                    return true;
                },
                token),
            stored => stored is null
                ? null
                : ManageDomains.Describe(caller, AuditActions.DomainOwnershipVerified, stored),
            cancellationToken);

        if (proven is null)
        {
            return false;
        }

        // The edge can hold the host as inactive or unknown, and the checks of the association files ask the edge.
        await cache.InvalidateHostAsync(proven.Host, cancellationToken);

        return true;
    }

    /// <summary>
    /// Stores the results of the checks, unless the domain lost the host that was checked, or was deleted.
    /// </summary>
    /// <returns><see langword="true"/> when the results are stored.</returns>
    private static Task<bool> StoreRunAsync(
        LinkDomain domain,
        DomainVerificationRun run,
        KyberwareCaller caller,
        DomainRepository domains,
        AuditLogWriter audit,
        CancellationToken cancellationToken) =>
        audit.RecordAsync(
            async token =>
            {
                if (await domains.ChangeAsync(domain.Id, stored => HasHostOf(stored, domain), token) is null)
                {
                    return false;
                }

                foreach (DomainVerification record in run.Runs)
                {
                    await domains.RecordVerificationAsync(record, token);
                }

                return true;
            },
            stored => stored
                ? AdministrativeAudit.Entry(
                    caller,
                    AuditActions.DomainVerified,
                    AuditActions.DomainSubject,
                    domain.Id.ToString(),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["host"] = domain.Host,
                        ["ok"] = run.Response.Ok ? "true" : "false",
                    })
                : null,
            cancellationToken);

    private static bool HasHostOf(LinkDomain stored, LinkDomain checkedDomain) =>
        string.Equals(stored.Host, checkedDomain.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the recent verification runs of a domain.</summary>
    /// <param name="id">The domain identifier.</param>
    /// <param name="domains">Domain storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The runs, newest first, or 404.</returns>
    /// <remarks>
    /// History rather than a single status column, because association file problems are usually
    /// intermittent and the useful question is "since when", not "right now".
    /// </remarks>
    public static async Task<IResult> HistoryAsync(
        Guid id,
        DomainRepository domains,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domains);

        LinkDomain? domain = await domains.GetAsync(id, cancellationToken);

        if (domain is null)
        {
            return KyberwareProblem.NotFound("There is no domain with that identifier.");
        }

        IReadOnlyList<DomainVerification> runs =
            await domains.GetVerificationHistoryAsync(id, HistoryLimit, cancellationToken);

        List<DomainVerificationRecord> items = new(runs.Count);

        foreach (DomainVerification run in runs)
        {
            items.Add(new DomainVerificationRecord
            {
                Kind = run.Kind,
                Status = run.Status,
                HttpStatus = run.HttpStatus,
                RedirectCount = run.RedirectCount,
                CheckedAt = run.CheckedAt,
            });
        }

        return TypedResults.Ok(new PagedResponse<DomainVerificationRecord>
        {
            Items = items,
            Total = items.Count,
        });
    }
}
