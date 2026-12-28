namespace Kyberware.Domain.Contracts;

/// <summary>Body of <c>POST /api/v1/admin/abuse-reports/{report_id}/decision</c>.</summary>
public sealed record TriageDecisionRequest
{
    /// <summary>
    /// The new status of the report: <c>triaged</c>, <c>confirmed</c>, <c>rejected</c> or <c>resolved</c>. The last two
    /// close the report.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>What you decided, and why. The report and the audit log keep this text.</summary>
    public required string ResolutionNote { get; init; }
}
