using System.Globalization;

namespace Kyberware.Cli.Webhooks;

/// <summary>
/// The control-plane paths and query names of the webhooks and their deliveries. Webhook and delivery
/// ids are written in the <c>D</c> format. Lists need an admin or owner key with <c>keys:read</c>,
/// every write an owner key with <c>keys:read</c> and <c>keys:write</c>.
/// </summary>
internal static class WebhookApi
{
    /// <summary>
    /// <c>GET</c> lists the webhooks, newest first (removed ones only with <see cref="IncludeDeleted"/>);
    /// <c>POST</c> adds one and answers with its signing secret.
    /// </summary>
    public const string Webhooks = "/api/v1/webhooks";

    /// <summary>
    /// <c>GET</c> lists the deliveries of every webhook, or of one (<see cref="SubscriptionId"/>), newest first. The
    /// server has no status filter.
    /// </summary>
    public const string Deliveries = Webhooks + "/deliveries";

    /// <summary>
    /// <c>POST</c> sends the given-up deliveries of the active webhooks again, at most <see cref="Limit"/>
    /// per request, optionally of one webhook (<see cref="SubscriptionId"/>).
    /// </summary>
    public const string ReplayDead = Deliveries + "/replay-dead";

    /// <summary>The query parameter that adds removed webhooks to the list: <c>include_deleted=true</c>.</summary>
    public const string IncludeDeleted = "include_deleted";

    /// <summary>The query parameter that narrows the deliveries (list and replay-dead) to one webhook id.</summary>
    public const string SubscriptionId = "subscription_id";

    /// <summary>The query parameter that adds each delivery's body to the list: <c>include_payload=true</c>.</summary>
    public const string IncludePayload = "include_payload";

    /// <summary>The query parameter that caps the deliveries one request sends again.</summary>
    public const string Limit = "limit";

    /// <summary>How many of the newest deliveries <c>watch</c> reads, and <c>deliveries list</c> without <c>--limit</c>.</summary>
    public const int NewestDeliveries = 100;

    /// <summary>The path of one webhook: <c>DELETE</c> switches it off for good.</summary>
    /// <param name="id">The webhook id.</param>
    /// <returns>The path.</returns>
    public static string Webhook(Guid id) => Webhooks + "/" + id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>The path that sends one signed test event to a webhook now (<c>POST</c>, no body).</summary>
    /// <param name="id">The webhook id.</param>
    /// <returns>The path.</returns>
    public static string Test(Guid id) => Webhook(id) + "/test";

    /// <summary>The path that sends one failed or given-up delivery again (<c>POST</c>, no body).</summary>
    /// <param name="deliveryId">The delivery id.</param>
    /// <returns>The path.</returns>
    public static string Replay(Guid deliveryId) =>
        Deliveries + "/" + deliveryId.ToString("D", CultureInfo.InvariantCulture) + "/replay";
}
