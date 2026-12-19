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
    /// <c>GET</c> lists the webhooks as a plain JSON array, newest first (removed ones included unless
    /// <see cref="OnlyActive"/> is <c>true</c>); <c>POST</c> adds one and answers with its signing secret.
    /// </summary>
    public const string Webhooks = "/api/v1/webhooks";

    /// <summary>
    /// <c>GET</c> lists the newest deliveries of every webhook as a plain JSON array, newest first; the
    /// server clamps <see cref="Limit"/> and has no status filter and no cursor.
    /// </summary>
    public const string Deliveries = Webhooks + "/deliveries";

    /// <summary>
    /// <c>POST</c> sends the given-up deliveries of the active webhooks again, at most <see cref="Limit"/>
    /// per request, optionally of one webhook (<see cref="SubscriptionId"/>).
    /// </summary>
    public const string ReplayDead = Deliveries + "/replay-dead";

    /// <summary>The query parameter of the webhook list that hides removed webhooks: <c>onlyActive=true</c>.</summary>
    public const string OnlyActive = "onlyActive";

    /// <summary>The query parameter that narrows the deliveries (list and replay-dead) to one webhook id.</summary>
    public const string SubscriptionId = "subscriptionId";

    /// <summary>The query parameter that adds each delivery's body to the list: <c>includePayload=true</c>.</summary>
    public const string IncludePayload = "includePayload";

    /// <summary>The query parameter that caps the deliveries listed or sent again.</summary>
    public const string Limit = "limit";

    /// <summary>The most deliveries the CLI asks for in one request (the server's default page size).</summary>
    public const int MaxDeliveries = 100;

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
