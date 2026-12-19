namespace Kyberware.Domain.Contracts;

/// <summary>Result of <c>POST /api/v1/webhooks/{id}/test</c>.</summary>
/// <remarks>
/// Synchronous on purpose. The whole value of the test button is that the integrator presses it and
/// immediately learns whether their endpoint answered, what it answered, and how long it took —
/// queueing it and answering 202 would move the answer into a log they have not built yet.
/// </remarks>
public sealed record TestWebhookResponse
{
    /// <summary>Whether the endpoint accepted the delivery.</summary>
    public required bool Delivered { get; init; }

    /// <summary>Outcome: <c>delivered</c>, <c>failed</c> or <c>unsendable</c>.</summary>
    public required string Outcome { get; init; }

    /// <summary>HTTP status the endpoint returned, when it answered.</summary>
    public int? ResponseCode { get; init; }

    /// <summary>Short description of the failure, when there was one.</summary>
    public string? Error { get; init; }

    /// <summary>How long the attempt took, in milliseconds.</summary>
    public required int ElapsedMs { get; init; }

    /// <summary>The exact body that was signed and sent, so the integrator can replay the check.</summary>
    public required string Payload { get; init; }

    /// <summary>Key identifier named in the <c>v2</c> slot of the signature.</summary>
    public string? SigningKeyId { get; init; }
}
