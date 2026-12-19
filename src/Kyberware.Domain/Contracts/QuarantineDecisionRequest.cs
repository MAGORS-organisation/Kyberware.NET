using System.ComponentModel.DataAnnotations;

namespace Kyberware.Domain.Contracts;

/// <summary>Body of a quarantine or release decision.</summary>
public sealed record QuarantineDecisionRequest
{
    /// <summary>
    /// Why the link is being withdrawn, or why the withdrawal is being lifted. Recorded in the
    /// audit trail and sent to the owning tenant.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    [StringLength(1000, MinimumLength = 1)]
    public required string Reason { get; init; }
}
