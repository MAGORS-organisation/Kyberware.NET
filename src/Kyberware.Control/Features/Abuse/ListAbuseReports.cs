using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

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
    /// <summary>Default page size when the caller does not ask for one.</summary>
    private const int DefaultLimit = 50;

    /// <summary>Lists the reports filed against the calling tenant's links.</summary>
    /// <param name="status">Restrict to one status, or <see langword="null"/> for all.</param>
    /// <param name="limit">Maximum number of rows.</param>
    /// <param name="reports">Report storage.</param>
    /// <param name="tenantContext">The tenant in scope.</param>
    /// <param name="options">Abuse options, read for the page size cap.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reports, oldest first.</returns>
    public static async Task<IResult> HandleTenantAsync(
        string? status,
        int? limit,
        AbuseRepository reports,
        ITenantContext tenantContext,
        IOptionsMonitor<AbuseOptions> options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(tenantContext);
        ArgumentNullException.ThrowIfNull(options);

        if (tenantContext.TenantId is null)
        {
            return KyberwareProblemResults.Unauthorized(
                "This endpoint is scoped to a tenant and the request established none.");
        }

        if (!TryReadPage(status, limit, options.CurrentValue, out int pageSize, out IResult failure))
        {
            return failure;
        }

        IReadOnlyList<AbuseReport> rows = await reports.ListAsync(status, pageSize, cancellationToken);

        return TypedResults.Ok(new PagedResponse<AbuseReportDetailResponse>
        {
            Items = Project(rows),
            Total = rows.Count,
        });
    }

    /// <summary>Lists the instance operator's triage queue across every tenant.</summary>
    /// <param name="status">Restrict to one status, or <see langword="null"/> for all.</param>
    /// <param name="limit">Maximum number of rows.</param>
    /// <param name="reports">Report storage.</param>
    /// <param name="options">Abuse options, read for the page size cap.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reports, oldest first — the reaction target runs from submission.</returns>
    public static async Task<IResult> HandleTriageAsync(
        string? status,
        int? limit,
        AbuseRepository reports,
        IOptionsMonitor<AbuseOptions> options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(options);

        if (!TryReadPage(status, limit, options.CurrentValue, out int pageSize, out IResult failure))
        {
            return failure;
        }

        IReadOnlyList<AbuseReport> rows =
            await reports.ListForTriageAsync(status, pageSize, cancellationToken);

        return TypedResults.Ok(new PagedResponse<AbuseReportDetailResponse>
        {
            Items = Project(rows),
            Total = rows.Count,
        });
    }

    /// <summary>Validates the paging and filtering parameters.</summary>
    /// <param name="status">The requested status filter.</param>
    /// <param name="limit">The requested page size.</param>
    /// <param name="options">Abuse options.</param>
    /// <param name="pageSize">The page size to apply.</param>
    /// <param name="failure">The problem document when validation failed.</param>
    /// <returns><see langword="true"/> when the parameters are usable.</returns>
    private static bool TryReadPage(
        string? status,
        int? limit,
        AbuseOptions options,
        out int pageSize,
        out IResult failure)
    {
        pageSize = Math.Clamp(limit ?? DefaultLimit, 1, options.MaxTriagePageSize);

        if (!string.IsNullOrWhiteSpace(status)
            && !AbuseReasonNames.TryNormalizeClosingStatus(status, out _)
            && !string.Equals(status, AbuseReasonNames.StatusNew, StringComparison.Ordinal))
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

    /// <summary>Renders stored reports for an operator.</summary>
    /// <param name="rows">The stored reports.</param>
    /// <returns>The rendered rows.</returns>
    private static List<AbuseReportDetailResponse> Project(IReadOnlyList<AbuseReport> rows)
    {
        List<AbuseReportDetailResponse> items = new(rows.Count);

        foreach (AbuseReport row in rows)
        {
            items.Add(new AbuseReportDetailResponse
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
            });
        }

        return items;
    }
}
