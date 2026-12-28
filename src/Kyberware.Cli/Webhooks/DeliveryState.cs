using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Webhooks;

/// <summary>
/// The states of a webhook delivery as the server sends them, and the words the CLI shows for them.
/// </summary>
/// <remarks>
/// A status is compared trimmed and ignoring case, exactly as <c>kyberware status</c> counts the
/// deliveries (<c>HealthChecks.WebhooksItem</c>), so <c>webhooks deliveries list</c> and <c>watch</c>
/// count the same set: <c>" DEAD "</c> is given up, <c>"Pending"</c> is pending. A pending delivery
/// with an error has failed at least once and will be retried; one without is waiting for its first
/// attempt (or is being sent).
/// </remarks>
internal static class DeliveryState
{
    /// <summary>The status of a delivery that waits for its next attempt.</summary>
    public const string Pending = "pending";

    /// <summary>The status of a delivery the endpoint accepted.</summary>
    public const string Delivered = "delivered";

    /// <summary>A status that the API does not have now. A later server could send it, and then it counts as a failure.</summary>
    public const string Failed = "failed";

    /// <summary>The status of a delivery whose attempts are used up: it was given up.</summary>
    public const string Dead = "dead";

    /// <summary>The word for a delivery the endpoint accepted.</summary>
    private const string DeliveredWord = "delivered";

    /// <summary>The word for a pending delivery that failed and will be retried.</summary>
    private const string RetryingWord = "retrying";

    /// <summary>The word for a pending delivery that has not failed yet.</summary>
    private const string WaitingWord = "waiting";

    /// <summary>The word for a delivery with the status <see cref="Failed"/>.</summary>
    private const string FailedWord = "failed";

    /// <summary>The word for a delivery that was given up (<see cref="Dead"/>).</summary>
    private const string GivenUpWord = "given up";

    /// <summary>
    /// The word for a delivery's state: <c>delivered</c>, <c>retrying</c>, <c>waiting</c>,
    /// <c>failed</c>, <c>given up</c>, or the status as the server sent it, with every invisible
    /// character made visible (<see cref="TerminalText.Reveal(string)"/>).
    /// </summary>
    /// <param name="delivery">The delivery.</param>
    /// <returns>The word.</returns>
    public static string Word(WebhookDeliveryResponse delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        if (Has(delivery, Delivered))
        {
            return DeliveredWord;
        }

        if (Has(delivery, Pending))
        {
            return string.IsNullOrEmpty(delivery.LastError) ? WaitingWord : RetryingWord;
        }

        if (Has(delivery, Failed))
        {
            return FailedWord;
        }

        return Has(delivery, Dead) ? GivenUpWord : TerminalText.Reveal(delivery.Status ?? string.Empty);
    }

    /// <summary>Whether a delivery was given up: its status is <see cref="Dead"/>.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <returns><see langword="true"/> when the server gave the delivery up.</returns>
    public static bool IsGivenUp(WebhookDeliveryResponse delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return Has(delivery, Dead);
    }

    /// <summary>
    /// Whether a delivery failed and will be retried: its status is <see cref="Pending"/> and it carries
    /// an error.
    /// </summary>
    /// <param name="delivery">The delivery.</param>
    /// <returns><see langword="true"/> when the delivery is retrying.</returns>
    public static bool IsRetrying(WebhookDeliveryResponse delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return Has(delivery, Pending) && !string.IsNullOrEmpty(delivery.LastError);
    }

    /// <summary>Whether a delivery has a status, ignoring case and surrounding white space.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="status">The status, lower case.</param>
    /// <returns><see langword="true"/> when it has the status.</returns>
    private static bool Has(WebhookDeliveryResponse delivery, string status) =>
        string.Equals((delivery.Status ?? string.Empty).Trim(), status, StringComparison.OrdinalIgnoreCase);
}
