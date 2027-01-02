using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Abuse;

/// <summary>
/// <c>POST /abuse-reports</c> — the public notice and action form.
/// </summary>
/// <remarks>
/// <para>
/// Anonymous and rate limited. The endpoint exists for hygiene and for the Digital Services Act:
/// article 16 requires a hosting service to offer a mechanism for notifying it of illegal content
/// and to handle those notices in a traceable way. A link shortener carrying user supplied targets
/// is very likely such a service, so the submission instant, the decision, the decision instant and
/// the reason are all recorded — that record is the compliance artefact, not the form itself.
/// </para>
/// <para>
/// The answer never reveals whether the reported link exists. A form that answers "unknown link"
/// is an oracle: it tells anyone with a list of candidate slugs which ones are live, which is slug
/// enumeration with the rate limit of a public form rather than of the resolve path. So the identifier and the time of the
/// answer come from one reading of the clock for each URL, and each answer needs the same time.
/// </para>
/// </remarks>
public static class SubmitAbuseReport
{
    /// <summary>Log category of this use case.</summary>
    private const string LogCategory = "Kyberware.Control.Features.Abuse.SubmitAbuseReport";

    /// <summary>
    /// The most characters of a reported URL. No address that an edge node answers is longer: its request line has at most 8,192
    /// bytes, and the scheme and the host are not a part of this line.
    /// </summary>
    internal const int MaxUrlLength = 8_500;

    /// <summary>The most characters of an e-mail address: 64 before the @, and 255 after it.</summary>
    internal const int MaxReporterEmailLength = 320;

    /// <summary>
    /// How long after the start of its request a report gets its answer. A report about a link needs one transaction more, and a
    /// faster answer to the other ones would tell which links exist.
    /// </summary>
    internal static readonly TimeSpan TimeOfAnAnswer = TimeSpan.FromMilliseconds(500);

    /// <summary>Handles a submission.</summary>
    /// <param name="request">The report.</param>
    /// <param name="locator">Resolves the reported URL to a link.</param>
    /// <param name="reports">Report storage.</param>
    /// <param name="audit">Audit trail.</param>
    /// <param name="tenantContext">Tenant scope, entered for the reported link's tenant.</param>
    /// <param name="hasher">Turns a reporter address into the stored hash.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="options">Abuse options.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>202 with an acknowledgement, or 400 when the submission is unusable.</returns>
    public static async Task<IResult> HandleAsync(
        CreateAbuseReportRequest request,
        AbuseLinkLocator locator,
        AbuseRepository reports,
        AuditLogWriter audit,
        ITenantContext tenantContext,
        ReporterEmailHasher hasher,
        AbuseMetrics metrics,
        IOptionsMonitor<AbuseOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(locator);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(tenantContext);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        long start = timeProvider.GetTimestamp();
        ILogger logger = loggerFactory.CreateLogger(LogCategory);

        AbuseOptions current = options.CurrentValue;
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(request.Url))
        {
            errors["url"] = ["The reported URL is required."];
        }

        TextLimit.Check(request.Url, MaxUrlLength, "url", errors);
        TextLimit.Check(request.ReporterEmail, MaxReporterEmailLength, "reporter_email", errors);

        if (!AbuseReasonNames.TryNormalizeReason(request.Reason, out string reason))
        {
            errors["reason"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The reason must be one of: {string.Join(", ", AbuseReasonNames.Reasons)}."),
            ];
        }

        if (request.Details is { Length: > 0 } details && details.Length > current.MaxDetailsLength)
        {
            errors["details"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The detail text must not exceed {current.MaxDetailsLength} characters."),
            ];
        }
        else if (request.Details?.Contains('\0') == true)
        {
            // PostgreSQL cannot store this character. It sees only the report about a link that exists, so its refusal
            // would tell which links exist.
            errors["details"] = ["The detail text must not have the character U+0000."];
        }

        if (errors.Count > 0)
        {
            // Refusing a malformed submission is not an oracle: nothing here depends on whether the
            // link exists, only on the shape of what was sent.
            return KyberwareProblemResults.ValidationFailed(
                "The abuse report could not be accepted as submitted.",
                errors);
        }

        // PostgreSQL stores microseconds, so the answer has no finer time than the stored report.
        DateTimeOffset now = timeProvider.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));

        AbuseReportResponse answer = new()
        {
            Id = Guid.CreateVersion7(now),
            Status = AbuseReasonNames.StatusNew,
            CreatedAt = now,
        };
        LocatedLink? located = await locator.FindAsync(request.Url, cancellationToken);

        if (located is null)
        {
            metrics.ReportAccepted(reason, matched: false);

            // Logged at information without the reported URL: the submission is attacker controlled
            // text, and a full URL in an operational log is a query string in an operational log.
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "An abuse report was submitted for a URL that is not a link of this instance. Reason: {Reason}.",
                    reason);
            }

            return await AcceptedAsync(answer, start, timeProvider, cancellationToken);
        }

        byte[]? reporterHash = hasher.Hash(request.ReporterEmail);

        AbuseReport? stored;

        // The entry belongs in the trail of the tenant whose link was reported.
        using (tenantContext.BeginScope(located.TenantId))
        {
            stored = await audit.RecordAsync(
                token => reports.CreateReportAsync(
                    answer.Id,
                    answer.CreatedAt,
                    located.LinkId,
                    reason,
                    request.Details,
                    reporterHash,
                    token),
                report => report is null
                    ? null
                    : AdministrativeAudit.Entry(
                        RequestActor.System,
                        "abuse_report.received",
                        "abuse_report",
                        report.Id.ToString(),
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["reason"] = reason,
                            ["link_id"] = report.LinkId.ToString(CultureInfo.InvariantCulture),
                            ["has_reporter_contact"] = reporterHash is null ? "false" : "true",
                        }),
                cancellationToken);
        }

        if (stored is null)
        {
            // The link was removed between the lookup and the write. The reporter still gets the
            // same acknowledgement, for the same reason as above.
            metrics.ReportAccepted(reason, matched: false);

            return await AcceptedAsync(answer, start, timeProvider, cancellationToken);
        }

        metrics.ReportAccepted(reason, matched: true);

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Abuse report {ReportId} accepted for link {LinkId}. Reason: {Reason}.",
                stored.Id,
                stored.LinkId,
                reason);
        }

        return await AcceptedAsync(answer, start, timeProvider, cancellationToken);
    }

    /// <summary>Gives the acknowledgement, identical for a matched and an unmatched report.</summary>
    /// <param name="response">The acknowledgement body.</param>
    /// <param name="start">The timestamp at which the request started.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Ends the wait when the client is gone.</param>
    /// <returns>202 Accepted, not before <see cref="TimeOfAnAnswer"/>.</returns>
    /// <remarks>
    /// 202 rather than 201: the report has been received, and whether anything is created — or
    /// acted upon — is the operator's decision, not the reporter's.
    /// </remarks>
    internal static async Task<IResult> AcceptedAsync(
        AbuseReportResponse response,
        long start,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        TimeSpan rest = TimeOfAnAnswer - timeProvider.GetElapsedTime(start);

        if (rest > TimeSpan.Zero)
        {
            await Task.Delay(rest, timeProvider, cancellationToken);
        }

        return TypedResults.Accepted((string?)null, response);
    }
}
