using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Kyberware.Control.Features.Abuse;

/// <summary>
/// <c>PATCH /api/v1/abuse-reports/{id}</c> — the operator's decision on a notice.
/// </summary>
/// <remarks>
/// <para>
/// The decision, its reason and the instant it was taken are all written, because a notice and
/// action mechanism that cannot show what was decided and when is not a mechanism. The Digital
/// Services Act asks for a statement of reasons; the resolution note is where it lives, and it is
/// mandatory for every closing status including a rejection.
/// </para>
/// <para>
/// Closing a report is not the same act as withdrawing the link. They are separate endpoints on
/// purpose: a confirmed report about a link that has already been quarantined should not quarantine
/// it twice, and a rejected report must not touch it at all.
/// </para>
/// </remarks>
public static class TriageAbuseReport
{
    /// <summary>Audit action recorded when a report is decided.</summary>
    public const string AuditAction = "abuse_report.decided";

    /// <summary>Log category of this use case.</summary>
    private const string LogCategory = "Kyberware.Control.Features.Abuse.TriageAbuseReport";

    /// <summary>Longest statement of reasons, without the white space at its ends.</summary>
    internal const int MaxNoteLength = 4_000;

    /// <summary>Records a decision on one report.</summary>
    /// <param name="reportId">The report.</param>
    /// <param name="request">The decision.</param>
    /// <param name="http">The request, for the operator taking the decision.</param>
    /// <param name="reports">Report storage.</param>
    /// <param name="locator">Used to find the tenant the report belongs to, for the audit entry.</param>
    /// <param name="audit">Audit trail.</param>
    /// <param name="tenantContext">Tenant scope, entered for the reported link's tenant.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204 when the decision was recorded, 404 when the report does not exist.</returns>
    public static async Task<IResult> HandleAsync(
        [FromRoute(Name = "report_id")] Guid reportId,
        TriageDecisionRequest request,
        HttpContext http,
        AbuseRepository reports,
        AbuseLinkLocator locator,
        AuditLogWriter audit,
        ITenantContext tenantContext,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(locator);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(tenantContext);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        KyberwareCaller caller = http.RequireKyberwareCaller();
        ILogger logger = loggerFactory.CreateLogger(LogCategory);

        if (!AbuseReasonNames.TryNormalizeClosingStatus(request.Status, out string status))
        {
            return KyberwareProblemResults.ValidationFailed(
                "The decision does not name a status an operator may set.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["status"] =
                    [
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Allowed: {string.Join(", ", AbuseReasonNames.ClosingStatuses)}."),
                    ],
                });
        }

        if (string.IsNullOrWhiteSpace(request.ResolutionNote))
        {
            return KyberwareProblemResults.ValidationFailed(
                "A decision has to carry a statement of reasons.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["resolution_note"] =
                        ["Say what was decided and why. This is the record the notice is answered from."],
                });
        }

        string trimmedNote = request.ResolutionNote.Trim();

        if (trimmedNote.Length > MaxNoteLength)
        {
            return KyberwareProblemResults.ValidationFailed(
                "The statement of reasons is too long.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["resolution_note"] =
                        [string.Create(CultureInfo.InvariantCulture, $"A resolution note must be at most {MaxNoteLength} characters.")],
                });
        }

        bool updated = false;

        // The decision belongs in the trail of the tenant whose link was reported.
        if (await locator.FindReportTenantAsync(reportId, cancellationToken) is Guid owner)
        {
            using (tenantContext.BeginScope(owner))
            {
                updated = await audit.RecordAsync(
                    token => reports.ResolveReportAsync(reportId, status, trimmedNote, token),
                    done => done
                        ? AdministrativeAudit.Entry(
                            caller,
                            AuditAction,
                            "abuse_report",
                            reportId.ToString("D", CultureInfo.InvariantCulture),
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["status"] = status,
                                ["note"] = trimmedNote,
                            })
                        : null,
                    cancellationToken);
            }
        }

        if (!updated)
        {
            return KyberwareProblemResults.NotFound("There is no abuse report with that identifier.");
        }

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Abuse report {ReportId} was decided as {Status}.",
                reportId,
                status);
        }

        return TypedResults.NoContent();
    }
}
