using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps the abuse handling routes.
/// </summary>
/// <remarks>
/// <para>
/// The submission form is anonymous and rate limited. It exists for hygiene and for article 16 of
/// the Digital Services Act, which requires a hosting service to offer a mechanism for notifying it
/// of illegal content and to handle those notices traceably — a link shortener carrying
/// user-supplied targets is very likely such a service. The submission instant, the decision, the
/// decision instant and the reason are all recorded; that record is the compliance artefact, not the
/// form.
/// </para>
/// <para>
/// Triage and quarantine are instance-operator actions, not tenant ones: the party whose link is
/// being withdrawn is not the party who decides. They therefore carry the same policy as tenant
/// administration, which is the policy that recognises the instance operator.
/// </para>
/// </remarks>
public static class AbuseEndpointExtensions
{
    /// <summary>
    /// The most bytes of a report. Each person can send one without a key, and many at once from different addresses. The longest
    /// details that <see cref="AbuseOptions.MaxDetailsLength"/> permits fit, also with six bytes of JSON for each character.
    /// </summary>
    private const int MaxReportBytes = 128 * 1024;

    /// <summary>Maps the public abuse form and the operator's triage routes.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapAbuse(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/abuse-reports", SubmitAbuseReport.HandleAsync)
            .AllowAnonymous()
            .RequireRateLimiting(AbuseServiceCollectionExtensions.ReportRateLimitPolicy)
            .WithName("SubmitAbuseReport")
            .WithTags("Abuse")
            .WithSummary("Reports the abuse of a short link.")
            .WithDescription(
                "Each person can send a report, without a credential. The answer is the same when the short link does not "
                + "exist, so nobody can use this route to find short links.")
            .WithMetadata(new RequestSizeLimitAttribute(MaxReportBytes))
            .Produces<AbuseReportResponse>(StatusCodes.Status202Accepted);

        RouteGroupBuilder tenant = app.MapGroup("/api/v1/abuse-reports").WithTags("Abuse");

        tenant.MapGet("/", ListAbuseReports.HandleTenantAsync)
            .RequireAuthorization(KyberwarePolicies.LinksRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListTenantAbuseReports")
            .WithSummary("Lists the abuse reports about the short links of your tenant, oldest first.")
            .WithPaging(AbuseRepository.Order)
            .Produces<PagedResponse<AbuseReportDetailResponse>>();

        RouteGroupBuilder triage = app.MapGroup("/api/v1/admin/abuse-reports").WithTags("Abuse triage");

        triage.MapGet("/", ListAbuseReports.HandleTriageAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListAbuseTriageQueue")
            .WithSummary("Lists the abuse reports about the short links of all tenants, oldest first.")
            .WithPaging(AbuseRepository.TriageOrder)
            .Produces<PagedResponse<AbuseReportDetailResponse>>();

        triage.MapPost("/{report_id:guid}/decision", TriageAbuseReport.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("TriageAbuseReport")
            .WithSummary("Records the decision about an abuse report.")
            .WithDescription(
                "The decision does not change the short link. To withdraw the short link, use `POST "
                + "/api/v1/admin/links/{link_id}/quarantine`.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        RouteGroupBuilder quarantine = app.MapGroup("/api/v1/admin/links").WithTags("Abuse triage");

        quarantine.MapPost("/{link_id}/quarantine", QuarantineLink.QuarantineAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("QuarantineLink")
            .WithSummary("Puts a short link into quarantine.")
            .WithDescription(
                "Visitors get HTTP `410` with an explanation. The tenant can read the short link, but not change, archive, "
                + "or delete it. The webhooks of the tenant get the event `link.quarantined` with the reason.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Release is a POST rather than a DELETE on the quarantine resource: the decision carries a
        // stated reason in its body, and a DELETE with a body is refused by proxies, by some client
        // libraries and by the minimal API binder itself.
        quarantine.MapPost("/{link_id}/quarantine/release", QuarantineLink.ReleaseAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("ReleaseLinkFromQuarantine")
            .WithSummary("Takes a short link out of quarantine.")
            .WithDescription(
                "The short link works again. The webhooks of the tenant get the event `link.released` with the reason.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
