using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

using Kyberware.Control.Features.Domains;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Workers;

/// <summary>
/// Verifies every registered domain's association files and DNS every night.
/// </summary>
/// <remarks>
/// <para>
/// This is the worker that catches the failure mode nobody notices. Association files break
/// silently: the customer's CDN starts redirecting, a content type changes from
/// <c>application/json</c> to <c>text/html</c>, a certificate expires, a new build is signed with
/// the upload certificate instead of the Play App Signing one. In every case deep links simply stop
/// opening the application and start opening a browser. Nothing errors, nothing logs, and the
/// customer's first signal is a drop in a conversion metric weeks later. The check runs on a
/// nightly schedule for exactly that reason.
/// </para>
/// <para>
/// The checks themselves are <see cref="DomainVerificationService"/> — the same code the
/// <c>POST /api/v1/domains/{id}/verify</c> endpoint runs when an operator presses the button. That
/// is deliberate and is the only sane arrangement: if the nightly pass had its own implementation,
/// the two would disagree eventually, and the operator pressing "verify" to reproduce a nightly
/// failure would get a green tick.
/// </para>
/// <para>
/// What this worker adds on top is the part only a scheduled pass can see. A host that stops
/// resolving <em>after</em> it has verified successfully is the visible signature of a subdomain
/// takeover: the customer pointed <c>link.customer.example</c> at a hosting provider with a CNAME,
/// later removed the resource but left the record, and anybody who now claims that name at the
/// provider inherits the domain — including its association files, which means they inherit the
/// ability to open the customer's application. A single manual verification cannot tell that apart
/// from a domain that was never set up; a nightly pass that remembers yesterday can. It is raised
/// as a takeover risk rather than as a transient network blip, because treating it as transient is
/// precisely how a takeover stays unnoticed for a month.
/// </para>
/// <para>
/// Every result is appended as a <c>domain_verifications</c> row rather than only summarised on the
/// domain, so the question an intermittent failure actually raises — "since when?" — has an answer.
/// A domain that fails also raises <c>domain.verification_failed</c> on the webhook outbox, so the
/// customer learns from their own systems rather than from ours.
/// </para>
/// </remarks>
public sealed partial class DomainVerificationWorker : LeaderElectedBackgroundService
{
    /// <summary>Job name, used as the advisory lock key and the metric tag.</summary>
    public const string Job = "kyberware.worker.domain-verification";

    /// <summary>Issue code the verification service raises when a host does not resolve to a public address.</summary>
    private const string DnsUnresolvedCode = "dns.unresolved";

    private readonly IServiceScopeFactory _scopes;
    private readonly IOptionsMonitor<WorkerOptions> _options;
    private readonly ILogger<DomainVerificationWorker> _logger;

    /// <summary>
    /// Creates the worker.
    /// </summary>
    /// <param name="scopes">Scope factory; every pass resolves its own scoped services.</param>
    /// <param name="leader">Leader election.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="options">Worker options.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public DomainVerificationWorker(
        IServiceScopeFactory scopes,
        PostgresLeaderLock leader,
        WorkerMetrics metrics,
        IOptionsMonitor<WorkerOptions> options,
        TimeProvider timeProvider,
        ILogger<DomainVerificationWorker> logger)
        : base(leader, metrics, timeProvider, logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override string JobName => Job;

    /// <inheritdoc />
    protected override bool IsEnabled =>
        _options.CurrentValue.Enabled && _options.CurrentValue.DomainVerification.Enabled;

    /// <inheritdoc />
    protected override TimeSpan Interval =>
        TimeSpan.FromMinutes(Math.Max(_options.CurrentValue.DomainVerification.IntervalMinutes, 1));

    /// <inheritdoc />
    protected override bool RunAtStartup => _options.CurrentValue.DomainVerification.RunAtStartup;

    /// <inheritdoc />
    protected override TimeSpan LockTimeout => TimeSpan.FromSeconds(_options.CurrentValue.LockTimeoutSeconds);

    /// <inheritdoc />
    protected override TimeSpan StartupJitter => TimeSpan.FromSeconds(_options.CurrentValue.StartupJitterSeconds);

    /// <inheritdoc />
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The domain and its files belong to a tenant. Whatever goes wrong with one of them is logged and counted, "
            + "and the domains of the other tenants still get their check.")]
    protected override async Task<string> RunPassAsync(CancellationToken cancellationToken)
    {
        DomainVerificationWorkerOptions options = _options.CurrentValue.DomainVerification;
        List<LinkDomain> registered;

        using (IServiceScope listing = _scopes.CreateScope())
        {
            registered = await ListDomainsAsync(
                listing.ServiceProvider.GetRequiredService<KyberwareDbContext>(), options.MaxDomainsPerRun, cancellationToken);
        }

        int checkedDomains = 0;
        int failing = 0;
        int takeoverRisks = 0;

        foreach (LinkDomain domain in registered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                (bool ok, bool takeoverRisk) = await CheckAsync(domain, options, cancellationToken);

                checkedDomains++;
                failing += ok ? 0 : 1;
                takeoverRisks += takeoverRisk ? 1 : 0;
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested && !DependencyUnavailableExceptionHandler.IsDependencyUnavailable(exception))
            {
                // For example, the tenant removed the domain during the check.
                failing++;
                LogNotChecked(_logger, domain.Host, exception);
            }
        }

        Metrics.Items(Job, "domain", checkedDomains);
        Metrics.Items(Job, "takeover_risk", takeoverRisks);
        Metrics.ReportDomainVerificationFailures(failing);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{checkedDomains} domains verified, {failing} failing, {takeoverRisks} possible takeovers.");
    }

    /// <summary>Checks one domain, and records what the check found.</summary>
    /// <returns>Whether all checks passed, and whether the host looks like a subdomain takeover.</returns>
    private async Task<(bool Ok, bool TakeoverRisk)> CheckAsync(
        LinkDomain domain,
        DomainVerificationWorkerOptions options,
        CancellationToken cancellationToken)
    {
        // A scope for each domain: after an error, the context still has the rows that it could not store.
        using IServiceScope scope = _scopes.CreateScope();

        // Every write below is a tenant owned row, so the pass enters the owning tenant's scope
        // rather than dropping the filter. Cross-tenant reading is a listing concern; writing is
        // never one.
        using IDisposable tenantScope = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(domain.TenantId);

        // Read before this pass overwrites it. Whether the host was being served the last time it
        // was looked at is what tells a takeover from a host nobody has finished setting up.
        bool servedBefore = WasServed(domain);

        DomainVerificationRun run = await scope.ServiceProvider.GetRequiredService<DomainVerificationService>()
            .VerifyAsync(domain, cancellationToken);
        bool takeoverRisk = false;
        OutboxEvent? failure = null;

        if (!run.Response.Ok)
        {
            takeoverRisk = options.ReportUnresolvableAsTakeoverRisk && LooksLikeTakeover(servedBefore, run.Response);

            failure = FailureEvent(domain, run.Response, takeoverRisk, Clock.GetUtcNow());
        }

        // The checks above made the outbound requests; what they found is recorded together
        // with the event that announces a failure.
        if (!await scope.ServiceProvider.GetRequiredService<DomainRepository>()
            .RecordVerificationRunAsync(domain.Id, domain.Host, run.Runs, failure, cancellationToken))
        {
            // The owner of the host took it during the checks, so the results are not about this domain anymore.
            return (Ok: true, TakeoverRisk: false);
        }

        if (takeoverRisk)
        {
            LogTakeoverRisk(_logger, domain.Host, domain.LastVerifiedAt);
        }

        return (run.Response.Ok, takeoverRisk);
    }

    /// <summary>
    /// Whether a host was reachable and answering at its last check: any of its TLS or association
    /// file checks passed. A host that has never had DNS has none of them.
    /// </summary>
    /// <param name="domain">The domain as stored, before the current pass.</param>
    /// <returns><see langword="true"/> when at least one check had passed.</returns>
    internal static bool WasServed(LinkDomain domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        return string.Equals(domain.TlsStatus, DomainVerificationService.OkStatus, StringComparison.Ordinal)
            || string.Equals(domain.AasaStatus, DomainVerificationService.OkStatus, StringComparison.Ordinal)
            || string.Equals(domain.AssetlinksStatus, DomainVerificationService.OkStatus, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a failure looks like a subdomain takeover rather than a misconfiguration.
    /// </summary>
    /// <param name="servedBefore">Whether the host was being served when it was last checked
    /// (<see cref="WasServed"/>, read before this pass recorded anything).</param>
    /// <param name="response">What this pass found.</param>
    /// <returns><see langword="true"/> when a previously verified host has no public address anymore.</returns>
    /// <remarks>
    /// The two conditions together are what make this a signal rather than noise. A host that has
    /// never resolved is a customer who has not finished setting up their DNS; a host that resolved
    /// yesterday and does not resolve today, while the domain is still active and still serving
    /// links, is a record whose target has been removed. The second case is the one where somebody
    /// else can claim the name at the provider and inherit the association files.
    /// </remarks>
    internal static bool LooksLikeTakeover(bool servedBefore, DomainVerificationResponse response)
    {
        // Not "was it ever checked": every pass stamps the check time, failed ones included, so that
        // would call a host that has never had DNS a takeover from its second night onwards.
        if (!servedBefore)
        {
            return false;
        }

        // A host with a public and a private address fails the check of its name, but it still answers.
        if (response.Checks.Any(static check => check is { Kind: DomainVerificationService.TlsKind, Status: DomainVerificationService.OkStatus }))
        {
            return false;
        }

        foreach (VerificationCheckResult check in response.Checks)
        {
            if (!string.Equals(check.Kind, DomainVerificationService.DnsKind, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(check.Status, DomainVerificationService.FailedStatus, StringComparison.Ordinal))
            {
                return false;
            }

            foreach (string code in check.Codes)
            {
                if (string.Equals(code, DnsUnresolvedCode, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Builds the <c>domain.verification_failed</c> event.</summary>
    /// <param name="domain">The domain that failed.</param>
    /// <param name="response">What the verification found.</param>
    /// <param name="takeoverRisk">Whether the failure looks like a subdomain takeover.</param>
    /// <param name="now">The current instant, from the injected clock.</param>
    /// <returns>The event, for the outbox.</returns>
    internal static OutboxEvent FailureEvent(
        LinkDomain domain,
        DomainVerificationResponse response,
        bool takeoverRisk,
        DateTimeOffset now)
    {
        Dictionary<string, string> data = new(StringComparer.Ordinal)
        {
            ["domain_id"] = domain.Id.ToString(),
            ["host"] = domain.Host,
            ["takeover_risk"] = takeoverRisk ? "true" : "false",
        };

        foreach (VerificationCheckResult check in response.Checks)
        {
            data[check.Kind] = check.Status;

            if (check.Codes.Count > 0)
            {
                data[check.Kind + "_codes"] = string.Join(",", check.Codes);
            }
        }

        string payload = WebhookEventTypes.Render(
            WebhookEventTypes.DomainVerificationFailed,
            Guid.CreateVersion7(now),
            now,
            new ReadOnlyDictionary<string, string>(data));

        return new OutboxEvent(WebhookEventTypes.DomainVerificationFailed, payload);
    }

    /// <summary>Lists the domains to verify, least recently verified first.</summary>
    /// <remarks>
    /// Ordered so that a large instance whose pass is bounded still comes round to every domain: the
    /// ones checked longest ago go first, and a domain never verified sorts before all of them.
    /// </remarks>
    private static async Task<List<LinkDomain>> ListDomainsAsync(
        KyberwareDbContext db,
        int limit,
        CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = db.BeginCrossTenantScope(
            "the nightly verification pass covers every registered domain of the instance");

        return await db.Domains
            .AsNoTracking()
            .AcrossTenants()
            .Where(d => d.IsActive)
            .OrderBy(d => d.LastVerifiedAt.HasValue)
            .ThenBy(d => d.LastVerifiedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    [LoggerMessage(
        EventId = 5620,
        Level = LogLevel.Warning,
        Message = "Host {Host} does not resolve to a public address anymore, after verifying successfully at {LastVerifiedAt}. "
            + "If it is a CNAME whose target has been removed, somebody else can claim that name at "
            + "the provider and inherit this domain's association files and deep links. "
            + "Remove the record or restore the resource.")]
    private static partial void LogTakeoverRisk(ILogger logger, string host, DateTimeOffset? lastVerifiedAt);

    [LoggerMessage(
        EventId = 5621,
        Level = LogLevel.Warning,
        Message = "The nightly check of host {Host} ended with an error, and the pass continues with the next domain.")]
    private static partial void LogNotChecked(ILogger logger, string host, Exception exception);
}
