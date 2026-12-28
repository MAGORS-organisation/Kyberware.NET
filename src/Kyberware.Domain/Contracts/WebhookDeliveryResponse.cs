namespace Kyberware.Domain.Contracts;

/// <summary>A delivery of a webhook, with the result of its last attempt.</summary>
/// <remarks>
/// The payload is included because a customer debugging a failed integration needs to see what was
/// sent; the signature is not, because it is reproducible from the payload and the secret and
/// echoing it back would put it in one more place.
/// </remarks>
public sealed record WebhookDeliveryResponse
{
    /// <summary>The identifier of the delivery. The <c>id</c> in the payload is a different one: it identifies the event.</summary>
    public required Guid Id { get; init; }

    /// <summary>The webhook of the delivery.</summary>
    public required Guid SubscriptionId { get; init; }

    /// <summary>The type of the event.</summary>
    public required string EventType { get; init; }

    /// <summary>
    /// The state of the delivery: <c>pending</c>, <c>delivered</c> or <c>dead</c>. The control plane does not send a
    /// <c>dead</c> delivery anymore.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>The number of the attempts.</summary>
    public required int Attempt { get; init; }

    /// <summary>The HTTP status of the last attempt, when the receiver answered.</summary>
    public int? ResponseCode { get; init; }

    /// <summary>What went wrong at the last attempt, as a short English text.</summary>
    public string? LastError { get; init; }

    /// <summary>When the control plane sends the delivery again.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>When the control plane stored the delivery.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the receiver accepted the delivery.</summary>
    public DateTimeOffset? DeliveredAt { get; init; }

    /// <summary>The exact body of the delivery. Only a list with <c>include_payload=true</c> has it.</summary>
    public string? Payload { get; init; }
}
