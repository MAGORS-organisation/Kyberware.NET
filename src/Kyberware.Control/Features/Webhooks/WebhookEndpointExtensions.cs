using System.ComponentModel;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;
using Kyberware.Persistence.Repositories;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// The webhook management endpoints.
/// </summary>
/// <remarks>
/// <para>
/// Authorization uses the credential policies rather than a policy of its own, and the choice is
/// deliberate: registering a subscription mints a shared secret, so it sits at the same level as
/// issuing an API key (<see cref="KyberwarePolicies.KeysWrite"/>, owner), while listing subscriptions and
/// deliveries and pressing the test button sit at the level of reading them
/// (<see cref="KyberwarePolicies.KeysRead"/>, admin). A dedicated <c>webhooks:*</c> scope would be a
/// better fit and is a deliberate omission: adding a policy name that
/// <c>AddKyberwareIdentity</c> does not register would fail closed at request time, and a webhook route
/// that 500s is worse than one that is guarded a notch too tightly.
/// </para>
/// </remarks>
public static class WebhookEndpointExtensions
{
    /// <summary>Largest management request body accepted, in bytes.</summary>
    private const int MaxRequestBytes = 32 * 1024;

    /// <summary>
    /// Maps the webhook subscription and delivery routes under <c>/api/v1/webhooks</c>.
    /// </summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapWebhooks(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/webhooks")
            .WithTags("Webhooks");

        group.MapGet("", ListWebhooks.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.KeysRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListWebhooks")
            .WithSummary("Lists the webhooks of the tenant, newest first.")
            .WithDescription("The answer does not have the secret of a webhook. Only the answer to its registration has it.")
            .WithPaging(WebhookRepository.Order)
            .Produces<PagedResponse<WebhookResponse>>();

        group.MapPost("", CreateWebhook.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("CreateWebhook")
            .WithSummary("Registers a webhook.")
            .WithDescription(
                "The host of `url` must have a public address. Only this answer has `secret`, the key for the `v1` "
                + "signature of each delivery. Store the `id` too: `v2` signs `t`, a full stop, this `id`, a full stop, and "
                + "the body. A delivery does not say which `id` your check must use. When the tenant has the maximum number of active webhooks, the answer is `409` "
                + "with the type `quota-exceeded`.")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .Produces<WebhookCreatedResponse>(StatusCodes.Status201Created, "application/json")
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}", static (
                [Description("The identifier of the webhook.")] Guid id,
                HttpContext context,
                Kyberware.Persistence.Repositories.WebhookRepository webhooks,
                Kyberware.Persistence.Repositories.AuditLogWriter audit,
                CancellationToken cancellationToken) =>
                DeleteWebhook.HandleAsync(id, context, webhooks, audit, cancellationToken))
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("DeleteWebhook")
            .WithSummary("Removes a webhook.")
            .WithDescription(
                "The webhook gets nothing anymore. The list has it only with `include_deleted=true`. Its deliveries stay in "
                + "the list of the deliveries.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/test", static (
                [Description("The identifier of the webhook.")] Guid id,
                WebhookDeliveryStore store,
                WebhookDispatcher dispatcher,
                WebhookSigningKeys keys,
                TimeProvider timeProvider,
                CancellationToken cancellationToken) =>
                SendTestWebhook.HandleAsync(id, store, dispatcher, keys, timeProvider, cancellationToken))
            // A write scope: the route makes the control plane send a real, signed request to the
            // tenant's receiver, which a read-only key has no business triggering.
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("TestWebhook")
            .WithSummary("Sends a test delivery to a webhook, and waits for the result.")
            .WithDescription(
                "The delivery has the event type `webhook.test` and the same signatures as each other delivery. A failed "
                + "test gives `200` too: read `outcome`.")
            .Produces<TestWebhookResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/deliveries", ListWebhooks.HandleDeliveriesAsync)
            .RequireAuthorization(KyberwarePolicies.KeysRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListWebhookDeliveries")
            .WithSummary("Lists the deliveries of the webhooks, newest first.")
            .WithDescription(
                "A delivery has its state, the number of its attempts, and the result of the last one. With "
                + "`include_payload=true`, it also has the body.")
            .WithPaging(WebhookRepository.DeliveryOrder)
            .Produces<PagedResponse<WebhookDeliveryResponse>>();

        group.MapPost("/deliveries/{id:guid}/replay", static (
                [Description("The identifier of the delivery.")] Guid id,
                HttpContext context,
                IWebhookReplayStore store,
                IAuditLogWriter audit,
                CancellationToken cancellationToken) =>
                ReplayWebhookDelivery.HandleSingleAsync(id, context, store, audit, cancellationToken))
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("ReplayWebhookDelivery")
            .WithSummary("Sends one delivery again.")
            .WithDescription(
                "The payload is the stored one, so its `id` does not change. The delivery gets new signatures, with the "
                + "time of the new attempt and with the key that signs then. When the receiver already accepted the delivery, "
                + "or when the webhook is not active, the answer is `409` with the type `write-conflict`.")
            .Produces<WebhookDeliveryReplayResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/deliveries/replay-dead", ReplayWebhookDelivery.HandleDeadAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("ReplayDeadWebhookDeliveries")
            .WithSummary("Sends the dead deliveries of the active webhooks again.")
            .WithDescription("A delivery is `dead` after its last attempt. The newest ones go first.")
            .Produces<WebhookDeliveryReplayResponse>(StatusCodes.Status200OK, "application/json");

        return app;
    }
}
