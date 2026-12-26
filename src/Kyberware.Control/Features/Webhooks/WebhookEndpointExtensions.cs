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
/// <para>
/// Bodies are read through the module's own source generated context rather than through the
/// framework binder, so the wire format of this module stays snake_case whatever the host
/// configured globally, and so a payload cannot be shaped by another slice's serializer options.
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
            .WithSummary("Lists the tenant's webhook subscriptions.")
            .WithDescription("The shared secret is never returned; it is shown once, at creation.")
            .WithPaging(WebhookRepository.Order)
            .Produces<PagedResponse<WebhookResponse>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("", CreateWebhook.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("CreateWebhook")
            .WithSummary("Registers a postback endpoint.")
            .WithDescription(
                "The destination is resolved and checked against the same target policy a link is "
                + "checked against, so a webhook cannot be aimed at a private, loopback or cloud "
                + "metadata address. The response carries the shared secret exactly once.")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .Produces<WebhookCreatedResponse>(StatusCodes.Status201Created, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}", static (
                Guid id,
                HttpContext context,
                Kyberware.Persistence.Repositories.WebhookRepository webhooks,
                Kyberware.Persistence.Repositories.AuditLogWriter audit,
                CancellationToken cancellationToken) =>
                DeleteWebhook.HandleAsync(id, context, webhooks, audit, cancellationToken))
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("DeleteWebhook")
            .WithSummary("Stops delivering to a subscription.")
            .WithDescription(
                "Deactivation rather than deletion: the delivery history stays, because it is the "
                + "only answer to a later question about what was and was not sent.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/test", static (
                Guid id,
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
            .WithSummary("Sends one signed test delivery and reports the result.")
            .WithDescription(
                "A real, fully signed delivery of type webhook.test through the same dispatcher the "
                + "worker uses. Synchronous, so the integrator learns immediately whether the "
                + "endpoint answered and what it answered.")
            .Produces<TestWebhookResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/deliveries", ListWebhooks.HandleDeliveriesAsync)
            .RequireAuthorization(KyberwarePolicies.KeysRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListWebhookDeliveries")
            .WithSummary("Lists recent delivery attempts.")
            .WithDescription(
                "The integrator's debugger: status, attempt count, response code and error for the "
                + "recent deliveries, optionally with the exact body that was signed and sent.")
            .WithPaging(WebhookRepository.DeliveryOrder)
            .Produces<PagedResponse<WebhookDeliveryResponse>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/deliveries/{id:guid}/replay", static (
                Guid id,
                HttpContext context,
                IWebhookReplayStore store,
                IAuditLogWriter audit,
                CancellationToken cancellationToken) =>
                ReplayWebhookDelivery.HandleSingleAsync(id, context, store, audit, cancellationToken))
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("ReplayWebhookDelivery")
            .WithSummary("Re-queues one failed or dead webhook delivery.")
            .WithDescription(
                "Moves a failed or dead delivery back to pending with the payload as it was stored, so "
                + "transient downstream outages can recover without re-emitting events. The delivery gets a new "
                + "signature: with the time of the new attempt, and with the key that signs then.")
            .Produces<WebhookDeliveryReplayResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/deliveries/replay-dead", ReplayWebhookDelivery.HandleDeadAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("ReplayDeadWebhookDeliveries")
            .WithSummary("Re-queues dead-letter webhook deliveries for active subscriptions.")
            .WithDescription(
                "Transitions exhausted ('dead') deliveries for active tenant subscriptions back to "
                + "pending in bounded batches.")
            .Produces<WebhookDeliveryReplayResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }
}
