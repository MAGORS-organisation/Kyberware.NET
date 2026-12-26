using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>
/// <c>POST /api/v1/webhooks/deliveries/{id}/replay</c> and
/// <c>POST /api/v1/webhooks/deliveries/replay-dead</c> — re-queues failed or dead webhook
/// deliveries for immediate retry with the payload as it was stored.
/// </summary>
public static class ReplayWebhookDelivery
{
    /// <summary>The deliveries that one request queues again when it has no <c>limit</c>.</summary>
    private const int DefaultBatch = 100;

    /// <summary>Re-queues one webhook delivery in the caller's tenant scope.</summary>
    /// <param name="deliveryId">The delivery identifier.</param>
    /// <param name="context">The HTTP request, for caller identity.</param>
    /// <param name="store">Tenant-scoped delivery replay store.</param>
    /// <param name="audit">Administrative audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// 200 with the queued identifier, 404 when no matching delivery exists in the tenant, or 409
    /// when the delivery already succeeded or its subscription is inactive.
    /// </returns>
    public static async Task<IResult> HandleSingleAsync(
        Guid deliveryId,
        HttpContext context,
        IWebhookReplayStore store,
        IAuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audit);

        KyberwareCaller caller = context.RequireKyberwareCaller();

        WebhookSingleReplayResult result = await audit.RecordAsync(
            token => store.ReplayDeliveryAsync(deliveryId, token),
            replay => replay.Status == WebhookReplayStatus.Replayed
                ? Describe(caller, deliveryId.ToString(), "single", replay.DeliveryId is null ? 0 : 1)
                : null,
            cancellationToken);

        switch (result.Status)
        {
            case WebhookReplayStatus.NotFound:
                return KyberwareProblemResults.NotFound("No such webhook delivery.");

            case WebhookReplayStatus.SubscriptionInactive:
                return KyberwareProblemResults.Conflict(
                    ProblemCodes.WriteConflict,
                    "The webhook subscription is inactive and cannot receive replayed deliveries.");

            case WebhookReplayStatus.AlreadyDelivered:
                return KyberwareProblemResults.Conflict(
                    ProblemCodes.WriteConflict,
                    "The webhook delivery was already accepted by the destination endpoint.");
        }

        IReadOnlyList<Guid> ids = result.DeliveryId is { } id ? [id] : [];

        WebhookDeliveryReplayResponse response = new()
        {
            ReplayedCount = ids.Count,
            DeliveryIds = ids,
        };

        return TypedResults.Json(response, WebhookJsonContext.Default.WebhookDeliveryReplayResponse);
    }

    /// <summary>Re-queues dead-letter webhook deliveries for active subscriptions in scope.</summary>
    /// <param name="subscriptionId">Restrict to one subscription, or <see langword="null"/> for all.</param>
    /// <param name="limit">Maximum rows to re-queue in one call.</param>
    /// <param name="context">The HTTP request, for caller identity.</param>
    /// <param name="store">Tenant-scoped delivery replay store.</param>
    /// <param name="audit">Administrative audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the count and identifiers queued.</returns>
    public static async Task<IResult> HandleDeadAsync(
        [FromQuery(Name = "subscription_id")] Guid? subscriptionId,
        [FromQuery(Name = "limit"), Range(1, PageLimits.Max), DefaultValue(DefaultBatch)] int? limit,
        HttpContext context,
        IWebhookReplayStore store,
        IAuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audit);

        KyberwareCaller caller = context.RequireKyberwareCaller();

        WebhookBatchReplayResult result = await audit.RecordAsync(
            token => store.ReplayDeadDeliveriesAsync(subscriptionId, limit ?? DefaultBatch, token),
            replay => replay.DeliveryIds.Count > 0
                ? Describe(
                    caller,
                    subscriptionId?.ToString() ?? caller.TenantId.ToString(),
                    "dead_batch",
                    replay.DeliveryIds.Count)
                : null,
            cancellationToken);

        WebhookDeliveryReplayResponse response = new()
        {
            ReplayedCount = result.DeliveryIds.Count,
            DeliveryIds = result.DeliveryIds,
        };

        return TypedResults.Json(response, WebhookJsonContext.Default.WebhookDeliveryReplayResponse);
    }

    /// <summary>Describes a replay for the audit trail.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="subjectId">What was replayed: a delivery, a subscription or the whole tenant.</param>
    /// <param name="mode">How the deliveries were chosen.</param>
    /// <param name="count">How many deliveries were queued again.</param>
    /// <returns>The entry.</returns>
    private static AuditLogEntry Describe(KyberwareCaller caller, string subjectId, string mode, int count) =>
        AdministrativeAudit.Entry(
            caller,
            AuditActions.WebhookDeliveryReplayed,
            AuditActions.WebhookSubject,
            subjectId,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = mode,
                ["replayed_count"] = count.ToString(CultureInfo.InvariantCulture),
            });
}
