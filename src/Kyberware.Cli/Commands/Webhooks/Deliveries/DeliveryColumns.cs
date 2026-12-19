using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// The columns and CSV rows of the delivery commands. CSV says <c>webhook_id</c>, never "subscription", carries
/// the server's texts raw and the times in ISO 8601.
/// </summary>
internal static class DeliveryColumns
{
    /// <summary>
    /// The table columns of <c>webhooks deliveries list</c>: <c>ID</c> (the short id), <c>Time</c>, <c>Event</c>,
    /// <c>Webhook</c> (<see cref="DeliveryText.WebhookCell"/>), <c>Status</c> (<see cref="DeliveryState.Word"/>)
    /// and <c>Result</c> (<see cref="DeliveryText.Result"/>).
    /// </summary>
    /// <param name="webhooks">The webhooks of the workspace by id.</param>
    /// <param name="zone">The time zone times are shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<WebhookDeliveryResponse>> Table(
        IReadOnlyDictionary<Guid, WebhookResponse> webhooks,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(webhooks);
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("ID", delivery => ShortId.Of(delivery.Id)),
            new("Time", delivery => DisplayFormat.Timestamp(delivery.CreatedAt, zone)),
            new("Event", delivery => TerminalText.Reveal(delivery.EventType ?? string.Empty)),
            new("Webhook", delivery => DeliveryText.WebhookCell(delivery, webhooks)),
            new("Status", DeliveryState.Word),
            new("Result", delivery => DeliveryText.Result(delivery, zone)),
        ];
    }

    /// <summary>
    /// The CSV columns of <c>webhooks deliveries list</c>:
    /// <c>id,webhook_id,url,event,status,state,attempt,response_code,last_error,next_attempt_at,created_at,delivered_at</c>,
    /// and <c>payload</c> last with <c>--payload</c>. <c>url</c> is the full URL of the webhook (empty when the list
    /// does not hold it), <c>status</c> the wire value and <c>state</c> the word of the table.
    /// </summary>
    /// <param name="webhooks">The webhooks of the workspace by id.</param>
    /// <param name="payload">Whether <c>--payload</c> was given.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<WebhookDeliveryResponse>> Csv(IReadOnlyDictionary<Guid, WebhookResponse> webhooks, bool payload)
    {
        ArgumentNullException.ThrowIfNull(webhooks);

        List<Column<WebhookDeliveryResponse>> columns =
        [
            new("id", delivery => WebhookColumns.Id(delivery.Id)),
            new("webhook_id", delivery => WebhookColumns.Id(delivery.SubscriptionId)),
            new("url", delivery => webhooks.TryGetValue(delivery.SubscriptionId, out WebhookResponse? webhook) ? webhook.Url : null),
            new("event", delivery => delivery.EventType),
            new("status", delivery => delivery.Status),
            new("state", DeliveryState.Word),
            new("attempt", delivery => delivery.Attempt.ToString(CultureInfo.InvariantCulture)),
            new("response_code", delivery => delivery.ResponseCode?.ToString(CultureInfo.InvariantCulture)),
            new("last_error", delivery => delivery.LastError),
            new("next_attempt_at", delivery => Iso(delivery.NextAttemptAt)),
            new("created_at", delivery => DisplayFormat.Iso(delivery.CreatedAt)),
            new("delivered_at", delivery => Iso(delivery.DeliveredAt)),
        ];
        if (payload)
        {
            columns.Add(new("payload", delivery => delivery.Payload));
        }

        return columns;
    }

    /// <summary>The CSV row of <c>replay</c> and <c>replay-dead</c>: <c>replayed_count,delivery_ids</c>, the ids joined with <c>;</c>.</summary>
    /// <param name="response">The replayed deliveries.</param>
    /// <returns>The labels and values.</returns>
    public static IReadOnlyList<(string Label, string? Value)> ReplayRow(WebhookDeliveryReplayResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        IReadOnlyList<Guid> ids = response.DeliveryIds ?? [];
        return
        [
            ("replayed_count", response.ReplayedCount.ToString(CultureInfo.InvariantCulture)),
            ("delivery_ids", string.Join(';', ids.Select(WebhookColumns.Id))),
        ];
    }

    /// <summary>An optional time in ISO 8601, or <see langword="null"/> for an absent one.</summary>
    /// <param name="value">The time.</param>
    /// <returns>The text.</returns>
    private static string? Iso(DateTimeOffset? value) => value is DateTimeOffset time ? DisplayFormat.Iso(time) : null;
}
