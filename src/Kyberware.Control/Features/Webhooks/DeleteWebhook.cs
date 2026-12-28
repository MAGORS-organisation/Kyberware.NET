using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Persistence.Repositories;

using Microsoft.AspNetCore.Http;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>
/// <c>DELETE /api/v1/webhooks/{id}</c> — stops delivering to a subscription.
/// </summary>
/// <remarks>
/// <para>
/// Deactivation, not deletion. The row stays, so the delivery history stays with it and a customer
/// asking "did you ever send us the conversions for that campaign?" can be answered from the
/// record rather than from memory. It is the same reasoning quarantine uses for abused links: quiet
/// removal destroys exactly the evidence that will be asked for later.
/// </para>
/// <para>
/// A subscription of another tenant answers 404, not 403. The tenant filter means the row is not in
/// the queryable at all, so the two cases are indistinguishable inside the process and therefore
/// indistinguishable from outside.
/// </para>
/// </remarks>
public static class DeleteWebhook
{
    /// <summary>Audit action recorded when a subscription is deactivated.</summary>
    public const string AuditAction = "webhook.deactivated";

    /// <summary>
    /// Handles a deactivation.
    /// </summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <param name="context">The request, for the authenticated caller.</param>
    /// <param name="webhooks">Subscription storage.</param>
    /// <param name="audit">Audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204 when it was deactivated, 404 when there is no such subscription here.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static async Task<IResult> HandleAsync(
        Guid subscriptionId,
        HttpContext context,
        WebhookRepository webhooks,
        AuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(webhooks);
        ArgumentNullException.ThrowIfNull(audit);

        KyberwareCaller caller = context.RequireKyberwareCaller();

        bool deactivated = await audit.RecordAsync(
            token => webhooks.DeactivateSubscriptionAsync(subscriptionId, token),
            done => done
                ? AdministrativeAudit.Entry(
                    caller,
                    AuditAction,
                    AuditActions.WebhookSubject,
                    subscriptionId.ToString(),
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["result"] = "deactivated" })
                : null,
            cancellationToken);

        return deactivated
            ? TypedResults.NoContent()
            : KyberwareProblemResults.NotFound("No such webhook subscription.");
    }
}
