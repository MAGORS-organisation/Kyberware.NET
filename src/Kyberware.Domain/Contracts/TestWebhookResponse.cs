namespace Kyberware.Domain.Contracts;

/// <summary>The result of a test delivery.</summary>
/// <remarks>
/// Synchronous on purpose. The whole value of the test button is that the integrator presses it and
/// immediately learns whether their endpoint answered, what it answered, and how long it took —
/// queueing it and answering 202 would move the answer into a log they have not built yet.
/// </remarks>
public sealed record TestWebhookResponse
{
    /// <summary>Whether the receiver accepted the delivery.</summary>
    public required bool Delivered { get; init; }

    /// <summary>
    /// What happened: <c>delivered</c>, <c>failed</c> or <c>unsendable</c>. <c>unsendable</c> says that the control
    /// plane could not send the request.
    /// </summary>
    public required string Outcome { get; init; }

    /// <summary>The HTTP status of the receiver, when it answered.</summary>
    public int? ResponseCode { get; init; }

    /// <summary>What went wrong, as a short English text.</summary>
    public string? Error { get; init; }

    /// <summary>How long the attempt took, in milliseconds.</summary>
    public required int ElapsedMs { get; init; }

    /// <summary>The exact body of the delivery, for a test of your own check of the signature.</summary>
    public required string Payload { get; init; }

    /// <summary>The <c>kid</c> of the key that made the <c>v2</c> signature.</summary>
    public string? SigningKeyId { get; init; }
}
