using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Abuse;

/// <summary>
/// Reading side of the abuse queue: the tenant's own reports, and the instance operator's triage
/// queue across every tenant.
/// </summary>
/// <remarks>
/// Two lists rather than one, because they answer to different people. A tenant may see reports
/// filed against its own links, and only those. The instance operator triages every tenant's
/// reports, because deciding whether a notice is well founded is the operator's duty under the
/// notice and action mechanism, not the duty of the party being complained about.
/// </remarks>
public static class ListAbuseReports
{
    /// <summary>Lists the reports filed against the calling tenant's links.</summary>
    /// <param name="status">Restrict to one status, or <see langword="null"/> for all.</param>
    /// <param name="page">Which page.</param>
    /// <param name="reports">Report storage.</param>
    /// <param name="tenantContext">The tenant in scope.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reports, oldest first.</returns>
    public static async Task<IResult> HandleTenantAsync(
        [FromQuery(Name = "status")] string? status,
        [AsParameters] PageQuery page,
        AbuseRepository reports,
        ITenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (tenantContext.TenantId is null)
        {
            return KyberwareProblemResults.Unauthorized(
                "This endpoint is scoped to a tenant and the request established none.");
        }

        if (!TryReadStatus(status, out string? normalized, out IResult failure))
        {
            return failure;
        }

        return TypedResults.Ok((await reports.ListAsync(normalized, page.Request, cancellationToken)).Map(Project));
    }

    /// <summary>Lists the instance operator's triage queue across every tenant.</summary>
    /// <param name="status">Restrict to one status, or <see langword="null"/> for all.</param>
    /// <param name="page">Which page.</param>
    /// <param name="reports">Report storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reports, oldest first — the reaction target runs from submission.</returns>
    public static async Task<IResult> HandleTriageAsync(
        [FromQuery(Name = "status")] string? status,
        [AsParameters] PageQuery page,
        AbuseRepository reports,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);

        if (!TryReadStatus(status, out string? normalized, out IResult failure))
        {
            return failure;
        }

        return TypedResults.Ok(
            (await reports.ListForTriageAsync(normalized, page.Request, cancellationToken)).Map(Project));
    }

    /// <summary>Reads the status filter.</summary>
    /// <param name="status">The requested status.</param>
    /// <param name="normalized">The status as it is stored, or <see langword="null"/> for all.</param>
    /// <param name="failure">The problem document when there is no such status.</param>
    /// <returns><see langword="true"/> when the filter is usable.</returns>
    private static bool TryReadStatus(string? status, out string? normalized, out IResult failure)
    {
        normalized = null;

        if (!string.IsNullOrWhiteSpace(status)
            && !AbuseReasonNames.TryNormalizeClosingStatus(status, out normalized))
        {
            normalized = string.Equals(status.Trim(), AbuseReasonNames.StatusNew, StringComparison.OrdinalIgnoreCase)
                ? AbuseReasonNames.StatusNew
                : null;
        }

        if (!string.IsNullOrWhiteSpace(status) && normalized is null)
        {
            failure = KyberwareProblemResults.ValidationFailed(
                "The status filter is not a known report status.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["status"] =
                    [
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Known statuses: {AbuseReasonNames.StatusNew}, "
                            + $"{string.Join(", ", AbuseReasonNames.ClosingStatuses)}."),
                    ],
                });

            return false;
        }

        failure = TypedResults.Empty;
        return true;
    }

    /// <summary>Renders a stored report for an operator.</summary>
    /// <param name="row">The stored report.</param>
    /// <returns>The item of the answer.</returns>
    private static AbuseReportDetailResponse Project(AbuseReport row) => new()
    {
        Id = row.Id,
        TenantId = row.TenantId,
        LinkId = row.LinkId.ToString(CultureInfo.InvariantCulture),
        Reason = row.Reason,
        Details = row.Details,
        Status = row.Status,
        HasReporterContact = row.ReporterEmailHash is { Length: > 0 },
        CreatedAt = row.CreatedAt,
        ResolvedAt = row.ResolvedAt,
        ResolutionNote = row.ResolutionNote,
    };
}
