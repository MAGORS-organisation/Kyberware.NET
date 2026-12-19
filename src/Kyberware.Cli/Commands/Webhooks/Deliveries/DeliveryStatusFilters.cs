using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// The <c>--status</c> values of <c>webhooks deliveries list</c>, in the words of its table, with the wire values
/// <c>dead</c> and <c>pending</c> as aliases. The server has no status filter, so the command filters the page it
/// returned.
/// </summary>
internal static class DeliveryStatusFilters
{
    /// <summary>
    /// The values in help, completion and messages: <c>failed</c>, <c>given-up</c>, <c>retrying</c>,
    /// <c>waiting</c>, <c>delivered</c>.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } = ["failed", "given-up", "retrying", "waiting", "delivered"];

    /// <summary>Reads a <c>--status</c> value, trimmed and ignoring case.</summary>
    /// <param name="text">The value as typed.</param>
    /// <returns>The filter.</returns>
    /// <exception cref="CliException">The value is not a known status (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static DeliveryStatusFilter Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return text.Trim().ToLowerInvariant() switch
        {
            "failed" => DeliveryStatusFilter.Failed,
            "given-up" or "dead" => DeliveryStatusFilter.GivenUp,
            "retrying" => DeliveryStatusFilter.Retrying,
            "waiting" => DeliveryStatusFilter.Waiting,
            "pending" => DeliveryStatusFilter.Pending,
            "delivered" => DeliveryStatusFilter.Delivered,
            _ => throw new CliException(
                "\"" + WebhookText.Echo(text.Trim()) + "\" is not a known status. Use one of: " + string.Join(", ", Names) + ".",
                ExitCodes.Usage),
        };
    }

    /// <summary>
    /// Whether a delivery is in a state: <c>delivered</c> is the status <c>delivered</c>; <c>given-up</c> is
    /// <c>dead</c>; <c>retrying</c> is pending with an error; <c>waiting</c> is pending without one;
    /// <c>pending</c> is either; <c>failed</c> is given up, retrying or the status <c>failed</c>. Statuses are
    /// compared trimmed and ignoring case, as <see cref="DeliveryState"/> does.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <param name="delivery">The delivery.</param>
    /// <returns><see langword="true"/> when the delivery is in the state.</returns>
    public static bool Matches(DeliveryStatusFilter filter, WebhookDeliveryResponse delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        bool retrying = DeliveryState.IsRetrying(delivery);
        return filter switch
        {
            DeliveryStatusFilter.Delivered => Has(delivery, DeliveryState.Delivered),
            DeliveryStatusFilter.GivenUp => DeliveryState.IsGivenUp(delivery),
            DeliveryStatusFilter.Retrying => retrying,
            DeliveryStatusFilter.Waiting => Has(delivery, DeliveryState.Pending) && !retrying,
            DeliveryStatusFilter.Pending => Has(delivery, DeliveryState.Pending),
            DeliveryStatusFilter.Failed => DeliveryState.IsGivenUp(delivery) || Has(delivery, DeliveryState.Failed) || retrying,
            _ => false,
        };
    }

    /// <summary>Whether a delivery has a status, ignoring case and surrounding white space.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="status">The status, lower case.</param>
    /// <returns><see langword="true"/> when it has the status.</returns>
    private static bool Has(WebhookDeliveryResponse delivery, string status) =>
        string.Equals((delivery.Status ?? string.Empty).Trim(), status, StringComparison.OrdinalIgnoreCase);
}
