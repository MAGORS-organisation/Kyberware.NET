using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.Extensions.Logging;

namespace Kyberware.Control.Features.Abuse;

/// <summary>
/// Withdraws a link from service and returns it, with the trail both actions have to leave.
/// </summary>
/// <remarks>
/// <para>
/// Quarantine, never deletion. A withdrawn link keeps its row and answers 410 Gone with an
/// explanation; a deleted one answers 404 and is indistinguishable from a slug that never existed.
/// The difference is the whole point: when a complaint about the same link arrives three months
/// later — from the reporter, from a registrar, from a regulator — the row, its timestamps and its
/// audit entries are the only way to answer it. Quiet removal destroys exactly the evidence the
/// operator will be asked for.
/// </para>
/// <para>
/// One service rather than a handler, because the same decision is taken by a person in the triage
/// queue and by the nightly re-check that finds a target has turned malicious. They must record the
/// same things and notify the same people; the only difference is the actor.
/// </para>
/// </remarks>
public sealed class LinkQuarantineService
{
    /// <summary>Action name recorded in the audit trail when a link is withdrawn.</summary>
    public const string QuarantineAction = "link.quarantined";

    /// <summary>Action name recorded in the audit trail when a link is returned to service.</summary>
    public const string ReleaseAction = "link.released";

    private readonly AbuseRepository _reports;
    private readonly AuditLogWriter _audit;
    private readonly ITenantContext _tenantContext;
    private readonly AbuseMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LinkQuarantineService> _logger;
    private readonly EdgeCaches _caches;

    /// <summary>Creates the service.</summary>
    /// <param name="reports">Report and quarantine storage.</param>
    /// <param name="audit">Audit trail.</param>
    /// <param name="tenantContext">Tenant scope.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="caches">Drops what the edge nodes hold of the link.</param>
    public LinkQuarantineService(
        AbuseRepository reports,
        AuditLogWriter audit,
        ITenantContext tenantContext,
        AbuseMetrics metrics,
        TimeProvider timeProvider,
        ILogger<LinkQuarantineService> logger,
        EdgeCaches caches)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(tenantContext);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(caches);

        _reports = reports;
        _audit = audit;
        _tenantContext = tenantContext;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _logger = logger;
        _caches = caches;
    }

    /// <summary>Withdraws a link from service.</summary>
    /// <param name="link">The link, already located across tenants.</param>
    /// <param name="reason">Why it is being withdrawn, recorded and sent to the tenant.</param>
    /// <param name="actor">Who decided.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see langword="true"/> when this call withdrew it, <see langword="false"/> when it was
    /// already withdrawn. Repeating the action is not an error: two operators reaching the same
    /// conclusion about the same link is a normal Tuesday.
    /// </returns>
    internal async Task<bool> QuarantineAsync(
        LocatedLink link,
        string reason,
        RequestActor actor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        bool changed = await RecordAsync(
            link,
            QuarantineAction,
            reason,
            actor,
            token => _reports.QuarantineLinkAsync(
                link.LinkId,
                Announcement(WebhookEventTypes.LinkQuarantined, reason),
                token),
            cancellationToken);

        await DropCachesAsync(link);

        if (!changed)
        {
            return false;
        }

        _metrics.QuarantineDecision("quarantine", actor == RequestActor.System ? "system" : "operator");
        _metrics.Blocked("manual", "blocked");

        _logger.LogWarning(
            "Link {LinkId} was withdrawn from service. Reason: {Reason}.",
            link.LinkId,
            reason);

        return true;
    }

    /// <summary>Returns a withdrawn link to service.</summary>
    /// <param name="link">The link, already located across tenants.</param>
    /// <param name="reason">Why the withdrawal is being lifted.</param>
    /// <param name="actor">Who decided.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when this call released it.</returns>
    internal async Task<bool> ReleaseAsync(
        LocatedLink link,
        string reason,
        RequestActor actor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        bool changed = await RecordAsync(
            link,
            ReleaseAction,
            reason,
            actor,
            token => _reports.ReleaseLinkAsync(
                link.LinkId,
                Announcement(WebhookEventTypes.LinkReleased, reason),
                token),
            cancellationToken);

        await DropCachesAsync(link);

        if (!changed)
        {
            return false;
        }

        _metrics.QuarantineDecision("release", actor == RequestActor.System ? "system" : "operator");

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation(
                "Link {LinkId} was returned to service. Reason: {Reason}.",
                link.LinkId,
                reason);
        }

        return true;
    }

    /// <summary>Drops what the edge nodes hold of a link.</summary>
    /// <param name="link">The link that was acted on.</param>
    /// <returns>A task that completes when the edge nodes have been told, or when that has failed.</returns>
    /// <remarks>
    /// Also when the link was in this state before. The same decision once more can reach the caches that the
    /// first missed.
    /// </remarks>
    private async Task DropCachesAsync(LocatedLink link)
    {
        if (!string.IsNullOrEmpty(link.Host) && !string.IsNullOrEmpty(link.Slug))
        {
            await _caches.DropLinkAsync(link.Host, link.Slug);
        }

        await _caches.DropTenantAsync(link.TenantId);
    }

    /// <summary>
    /// Renders the event that tells the tenant about the decision. The repository writes it in the
    /// transaction of the state change.
    /// </summary>
    /// <param name="eventType">Webhook event type.</param>
    /// <param name="reason">The stated reason.</param>
    /// <returns>The renderer, applied to the link as it will be stored.</returns>
    /// <remarks>
    /// The tenant is told. A link disappearing from service without a word is how a customer finds
    /// out from their own users, which is the worst possible way — and under the notice and action
    /// mechanism the affected party is entitled to know that a decision was taken and on what
    /// ground.
    /// </remarks>
    private Func<Link, OutboxEvent> Announcement(string eventType, string reason)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        return stored => Announce(eventType, stored, reason, now);
    }

    /// <summary>Renders the event of one decision.</summary>
    /// <param name="eventType">Webhook event type.</param>
    /// <param name="link">The link as it will be stored.</param>
    /// <param name="reason">The stated reason.</param>
    /// <param name="now">When the decision was taken.</param>
    /// <returns>The event.</returns>
    internal static OutboxEvent Announce(string eventType, Link link, string reason, DateTimeOffset now)
    {
        Dictionary<string, string> data = new(StringComparer.Ordinal)
        {
            ["link_id"] = link.Id.ToString(CultureInfo.InvariantCulture),
            ["reason"] = reason,
            ["decided_at"] = now.ToString("O", CultureInfo.InvariantCulture),
        };

        return new OutboxEvent(eventType, WebhookEventTypes.Render(eventType, Guid.CreateVersion7(now), now, data));
    }

    /// <summary>
    /// Changes the state of a link and records it in the trail of the tenant that owns the link, in one
    /// transaction.
    /// </summary>
    /// <param name="link">The link that is acted on.</param>
    /// <param name="action">Audit action name.</param>
    /// <param name="reason">The stated reason.</param>
    /// <param name="actor">Who decided.</param>
    /// <param name="change">Changes the state, and says whether there was anything to change.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when this call changed the state.</returns>
    private async Task<bool> RecordAsync(
        LocatedLink link,
        string action,
        string reason,
        RequestActor actor,
        Func<CancellationToken, Task<bool>> change,
        CancellationToken cancellationToken)
    {
        string linkId = link.LinkId.ToString(CultureInfo.InvariantCulture);

        using (_tenantContext.BeginScope(link.TenantId))
        {
            return await _audit.RecordAsync(
                change,
                done => done
                    ? AdministrativeAudit.Entry(
                        actor,
                        action,
                        AuditActions.LinkSubject,
                        linkId,
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["reason"] = reason,
                            ["link_id"] = linkId,
                        })
                    : null,
                cancellationToken);
        }
    }
}
