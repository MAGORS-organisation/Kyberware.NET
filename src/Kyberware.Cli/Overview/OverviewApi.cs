namespace Kyberware.Cli.Overview;

/// <summary>
/// The control-plane paths that only the workspace overview (<c>kyberware status</c>) reads: the
/// webhook subscriptions, their recent deliveries and the abuse reports filed against the workspace's
/// links. The other paths come from the resource services (<c>DomainApi</c>, <c>AppApi</c>,
/// <c>ApiKeyApi</c>, <c>LinkApi</c>, <c>AuthCommands.TenantPath</c>).
/// </summary>
internal static class OverviewApi
{
    /// <summary>
    /// <c>GET</c> lists the active webhook subscriptions. Needs an admin or owner key with <c>keys:read</c>.
    /// </summary>
    public const string Webhooks = "/api/v1/webhooks";

    /// <summary>
    /// <c>GET</c> lists the webhook deliveries of every subscription, newest first. Needs an admin or owner key
    /// with <c>keys:read</c>.
    /// </summary>
    public const string Deliveries = "/api/v1/webhooks/deliveries";

    /// <summary>
    /// <c>GET</c> lists the abuse reports filed against the workspace's links, oldest first; <c>status</c>
    /// filters. Needs a key with <c>links:read</c>.
    /// </summary>
    public const string AbuseReports = "/api/v1/abuse-reports";
}
