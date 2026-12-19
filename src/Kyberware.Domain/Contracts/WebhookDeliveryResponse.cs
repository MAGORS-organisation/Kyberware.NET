namespace Kyberware.Domain.Contracts;

/// <summary>One recorded delivery attempt, as the customer sees it.</summary>
/// <remarks>
/// The payload is included because a customer debugging a failed integration needs to see what was
/// sent; the signature is not, because it is reproducible from the payload and the secret and
/// echoing it back would put it in one more place.
/// </remarks>
public sealed record WebhookDeliveryResponse
{
    /// <summary>Delivery identifier, matching the <c>id</c> member of the payload envelope.</summary>
    public required Guid Id { get; init; }

    /// <summary>Subscription the delivery belongs to.</summary>
    public required Guid SubscriptionId { get; init; }

    /// <summary>Event type that was delivered.</summary>
    public required string EventType { get; init; }

    /// <summary>Delivery state: <c>pending</c>, <c>delivered</c>, <c>failed</c> or <c>dead</c>.</summary>
    public required string Status { get; init; }

    /// <summary>Attempts made so far.</summary>
    public required int Attempt { get; init; }

    /// <summary>HTTP status of the last attempt, when the endpoint answered.</summary>
    public int? ResponseCode { get; init; }

    /// <summary>Last error, truncated. Never carries request headers.</summary>
    public string? LastError { get; init; }

    /// <summary>When the next attempt is due.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>When the delivery was recorded.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the endpoint accepted it.</summary>
    public DateTimeOffset? DeliveredAt { get; init; }

    /// <summary>The exact body that was or will be sent.</summary>
    public string? Payload { get; init; }
}
