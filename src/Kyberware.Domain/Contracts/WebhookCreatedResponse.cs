namespace Kyberware.Domain.Contracts;

/// <summary>A new webhook. Only this answer has its secret.</summary>
/// <remarks>
/// Shown exactly once, like an API key. The stored copy is encrypted and the engine needs it to
/// compute the <c>v1</c> signature, so it could in principle be handed back later — and
/// deliberately is not. A secret that can be re-read is a secret that leaks through every future
/// read path somebody adds; a customer who lost it rotates the subscription, which is one request.
/// </remarks>
public sealed record WebhookCreatedResponse
{
    /// <summary>The identifier of the webhook. The check of the <c>v2</c> signature needs it, in this form.</summary>
    public required Guid Id { get; init; }

    /// <summary>Where the deliveries go.</summary>
    public required string Url { get; init; }

    /// <summary>The events that the webhook gets.</summary>
    public IReadOnlyList<string> EventTypes { get; init; } = [];

    /// <summary>Whether the webhook gets deliveries.</summary>
    public required bool IsActive { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// The secret for the <c>v1</c> signature, in base64. Decode it, and use the bytes as the key of an HMAC-SHA-256 of
    /// <c>t</c>, a full stop, and the body.
    /// </summary>
    public required string Secret { get; init; }

    /// <summary>
    /// The <c>kid</c> of the key that makes the <c>v2</c> signature now. The public key is in
    /// <c>/.well-known/jwks.json</c>. The signature covers <c>t</c>, a full stop, the <c>id</c> of the webhook, a full stop,
    /// and the body.
    /// </summary>
    public string? SigningKeyId { get; init; }
}
