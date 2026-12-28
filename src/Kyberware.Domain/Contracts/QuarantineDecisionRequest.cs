namespace Kyberware.Domain.Contracts;

/// <summary>Body of a decision about the quarantine of a short link.</summary>
public sealed record QuarantineDecisionRequest
{
    /// <summary>
    /// Why the short link goes into quarantine, or why the quarantine ends. The audit log has the reason, and the
    /// webhooks of the tenant get it.
    /// </summary>
    public required string Reason { get; init; }
}
