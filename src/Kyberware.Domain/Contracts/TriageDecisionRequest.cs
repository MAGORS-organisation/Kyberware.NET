using System.ComponentModel.DataAnnotations;

namespace Kyberware.Domain.Contracts;

/// <summary>Body of <c>PATCH /api/v1/abuse-reports/{id}</c>.</summary>
public sealed record TriageDecisionRequest
{
    /// <summary>
    /// The status to move the report to: <c>triaged</c>, <c>confirmed</c>,
    ///     <c>rejected</c> or <c>resolved</c>.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    public required string Status { get; init; }

    /// <summary>
    /// What was decided and why. Mandatory: this is the statement of reasons the notice is answered
    /// from, and it is what makes the decision auditable months later.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    [StringLength(4000, MinimumLength = 1)]
    public required string ResolutionNote { get; init; }
}
