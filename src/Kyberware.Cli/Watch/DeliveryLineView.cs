using Kyberware.Cli.Output;

namespace Kyberware.Cli.Watch;

/// <summary>One line of the recent deliveries.</summary>
/// <param name="Time">When the delivery was recorded: <c>HH:mm:ss</c> today, else the date and time.</param>
/// <param name="Mark">The mark of its state.</param>
/// <param name="Code">The HTTP status of its last attempt, or <c>-</c>.</param>
/// <param name="Event">The event type.</param>
/// <param name="Host">
/// The host of its webhook (or the webhook's short id when the latest list does not hold it), or
/// <see langword="null"/> when the lines belong to one webhook.
/// </param>
/// <param name="Detail">The state in words, with the next try of a retrying delivery; <see langword="null"/> for a delivered one.</param>
internal sealed record DeliveryLineView(string Time, ChecklistMark Mark, string Code, string Event, string? Host, string? Detail);
