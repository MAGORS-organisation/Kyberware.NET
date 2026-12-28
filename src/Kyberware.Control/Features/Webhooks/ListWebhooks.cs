using System.ComponentModel;

using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>
/// <c>GET /api/v1/webhooks</c> and <c>GET /api/v1/webhooks/deliveries</c> — what the tenant has
/// registered, and what happened to it.
/// </summary>
/// <remarks>
/// <para>
/// Neither listing ever includes a shared secret. The column is encrypted at rest and there is no
/// read path for it at all, which is the point: a listing endpoint is exactly the kind of place
/// where a field gets added "for convenience" and quietly turns an encrypted column into a
/// plaintext one.
/// </para>
/// <para>
/// The delivery listing is the integrator's debugger. When a customer says "we are not getting
/// callbacks", the answer is in the status, the attempt count, the response code and the error of
/// the recent rows — and having it in the API rather than in the operator's log is what keeps the
/// operator out of the conversation.
/// </para>
/// </remarks>
public static class ListWebhooks
{
    /// <summary>Lists the tenant's webhook subscriptions.</summary>
    /// <param name="includeDeleted">Whether the list also has the subscriptions that are not active: the removed ones, and the ones that were registered with <c>is_active</c> <c>false</c>.</param>
    /// <param name="page">Which page.</param>
    /// <param name="webhooks">Subscription storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the subscriptions, newest first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="webhooks"/> is <see langword="null"/>.</exception>
    public static async Task<IResult> HandleAsync(
        [FromQuery(Name = "include_deleted"), DefaultValue(false)] bool? includeDeleted,
        [AsParameters] PageQuery page,
        WebhookRepository webhooks,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(webhooks);

        PagedResponse<WebhookSubscription> rows =
            await webhooks.ListSubscriptionsAsync(includeDeleted ?? false, page.Request, cancellationToken);

        return TypedResults.Ok(rows.Map(static row => new WebhookResponse
        {
            Id = row.Id,
            Url = row.Url,
            EventTypes = row.EventTypes,
            IsActive = row.IsActive,
            CreatedAt = row.CreatedAt,
        }));
    }

    /// <summary>Lists recent delivery attempts.</summary>
    /// <param name="subscriptionId">Only the deliveries of this subscription.</param>
    /// <param name="includePayload">Whether each delivery has the body that was sent.</param>
    /// <param name="page">Which page.</param>
    /// <param name="webhooks">Delivery storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the deliveries, newest first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="webhooks"/> is <see langword="null"/>.</exception>
    public static async Task<IResult> HandleDeliveriesAsync(
        [FromQuery(Name = "subscription_id")] Guid? subscriptionId,
        [FromQuery(Name = "include_payload"), DefaultValue(false)] bool? includePayload,
        [AsParameters] PageQuery page,
        WebhookRepository webhooks,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(webhooks);

        PagedResponse<WebhookDelivery> rows =
            await webhooks.ListDeliveriesAsync(subscriptionId, page.Request, cancellationToken);

        return TypedResults.Ok(rows.Map(row => new WebhookDeliveryResponse
        {
            Id = row.Id,
            SubscriptionId = row.SubscriptionId,
            EventType = row.EventType,
            Status = row.Status,
            Attempt = row.Attempt,
            ResponseCode = row.ResponseCode,
            LastError = row.LastError,
            NextAttemptAt = row.NextAttemptAt,
            CreatedAt = row.CreatedAt,
            DeliveredAt = row.DeliveredAt,
            Payload = includePayload == true ? row.Payload : null,
        }));
    }
}
