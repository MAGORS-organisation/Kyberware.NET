namespace Kyberware.Cli.Webhooks;

/// <summary>
/// The event names a webhook may subscribe to: the server's closed set
/// (<c>WebhookEventTypes.All</c> of the control plane), in its order. The server compares them
/// ordinal, so the spelling here is the one to send.
/// </summary>
internal static class WebhookEvents
{
    /// <summary>
    /// Every event name, in the server's order: <c>attribution.created</c>, <c>link.created</c>,
    /// <c>link.updated</c>, <c>link.quarantined</c>, <c>link.released</c>,
    /// <c>domain.verification_failed</c>, <c>webhook.test</c>.
    /// </summary>
    public static IReadOnlyList<string> All { get; } =
    [
        "attribution.created",
        "link.created",
        "link.updated",
        "link.quarantined",
        "link.released",
        "domain.verification_failed",
        "webhook.test",
    ];

    /// <summary>Whether a name is one of <see cref="All"/>, compared ordinal as the server does.</summary>
    /// <param name="name">The event name.</param>
    /// <returns><see langword="true"/> when the server knows the name in exactly this spelling.</returns>
    public static bool IsKnown(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return All.Contains(name, StringComparer.Ordinal);
    }
}
