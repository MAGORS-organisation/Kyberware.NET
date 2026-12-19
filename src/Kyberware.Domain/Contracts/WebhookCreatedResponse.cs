namespace Kyberware.Domain.Contracts;

/// <summary>
/// Response to <c>POST /api/v1/webhooks</c>. The shared secret appears here and nowhere else.
/// </summary>
/// <remarks>
/// Shown exactly once, like an API key. The stored copy is encrypted and the engine needs it to
/// compute the <c>v1</c> signature, so it could in principle be handed back later — and
/// deliberately is not. A secret that can be re-read is a secret that leaks through every future
/// read path somebody adds; a customer who lost it rotates the subscription, which is one request.
/// </remarks>
public sealed record WebhookCreatedResponse
{
    /// <summary>Subscription identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>Destination URL.</summary>
    public required string Url { get; init; }

    /// <summary>Subscribed event types.</summary>
    public IReadOnlyList<string> EventTypes { get; init; } = [];

    /// <summary>Whether the subscription is active.</summary>
    public required bool IsActive { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// The shared secret, base64 encoded, shown exactly once. Feed it to an HMAC-SHA-256 over
    /// <c>t + "." + body</c> to verify the <c>v1</c> member of <c>Kyberware-Signature</c>.
    /// </summary>
    public required string Secret { get; init; }

    /// <summary>
    /// Key identifier of the asymmetric slot at the moment of creation, so an integrator knows
    /// which key of <c>/.well-known/jwks.json</c> to look for while testing.
    /// </summary>
    public string? SigningKeyId { get; init; }
}
