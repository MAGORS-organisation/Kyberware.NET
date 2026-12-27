namespace Kyberware.Domain.Contracts;

/// <summary>The deliveries that the control plane sends again.</summary>
public sealed record WebhookDeliveryReplayResponse
{
    /// <summary>The number of these deliveries.</summary>
    public required int ReplayedCount { get; init; }

    /// <summary>The identifiers of these deliveries. Their status is <c>pending</c> again.</summary>
    public required IReadOnlyList<Guid> DeliveryIds { get; init; }
}
