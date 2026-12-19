namespace Kyberware.Domain.Contracts;

/// <summary>Result of re-queueing failed or dead webhook deliveries.</summary>
public sealed record WebhookDeliveryReplayResponse
{
    /// <summary>Number of deliveries transitioned back to <c>pending</c>.</summary>
    public required int ReplayedCount { get; init; }

    /// <summary>Identifiers of the re-queued deliveries.</summary>
    public required IReadOnlyList<Guid> DeliveryIds { get; init; }
}
