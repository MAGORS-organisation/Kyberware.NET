using Kyberware.Analytics.Postgres;
using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Analytics;
using Kyberware.Control.Identity;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// The reporting endpoints.
/// </summary>
/// <remarks>
/// <para>
/// Every route here is behind <see cref="KyberwarePolicies.AnalyticsRead"/>, and every query is scoped to
/// the caller's own tenant by <see cref="AnalyticsQueryBinder"/> — there is no <c>tenant_id</c>
/// parameter anywhere in this surface and there will not be one.
/// </para>
/// <para>
/// The route worth pointing at is <c>/attribution-quality</c>. It publishes the split between
/// deterministic matches, probabilistic ones and installs that were not matched at all, with the
/// mean confidence of the guesses. Commercial measurement partners report one attributed number and
/// leave the composition unstated; stating it is the argument this product is built on, and it is
/// an endpoint rather than a footnote.
/// </para>
/// <para>
/// The tenant data export is mapped from here rather than from <c>MapTenants</c> because it is an
/// export and this is the export surface — the composition contract has no <c>MapExports</c>, and adding
/// one would be a change to a contract that other slices already code against.
/// </para>
/// </remarks>
public static class AnalyticsEndpointExtensions
{
    /// <summary>What the filters do to the numbers that are not clicks.</summary>
    private const string FiltersOfTheTotals =
        "A click has the platform of the browser, and an installation and its conversions have the platform of the app. "
        + "With link_id or campaign_id, a conversion counts when its installation is attributed to one of these short "
        + "links, and when it is not older than the click. Only the single events can tell this, and the control plane "
        + "keeps them for 30 days by default (Kyberware:Privacy:Retention:RawDays), so older conversions are missing then.";

    /// <summary>
    /// Maps the reporting routes under <c>/api/v1/analytics</c> and the tenant export under
    /// <c>/api/v1/exports</c>.
    /// </summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapAnalytics(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder analytics = app.MapGroup("/api/v1/analytics")
            .WithTags("Analytics")
            .RequireAuthorization(KyberwarePolicies.AnalyticsRead);

        analytics.MapGet("/timeseries", GetAnalytics.TimeSeriesAsync)
            .WithName("GetAnalyticsTimeSeries")
            .WithSummary("Clicks, installs and conversions over time.")
            .WithDescription(
                "Bucketed by hour, day, week or month, filtered by link, campaign, country or "
                + "platform. Bot traffic is excluded unless include_bots=true is passed explicitly, "
                + "because a crawler's click is a real event that must not inflate a campaign. "
                + FiltersOfTheTotals)
            .Produces<TimeSeriesResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        analytics.MapGet("/breakdown", GetAnalytics.BreakdownAsync)
            .WithName("GetAnalyticsBreakdown")
            .WithSummary("One dimension of the window, grouped and ranked.")
            .WithDescription(
                "The dimension is resolved against a fixed allowlist before any query is built, so "
                + "an unknown name is a validation error rather than a failed query. The installs and the "
                + "conversion values belong to the clicks of the window, also when they came after it.")
            .Produces<BreakdownResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        analytics.MapGet("/funnels", GetAnalytics.FunnelAsync)
            .WithName("GetAnalyticsFunnel")
            .WithSummary("Clicks to installs to attributed installs to conversions.")
            .WithDescription("The totals for the window, and the conversion rate they imply. " + FiltersOfTheTotals)
            .Produces<FunnelSummary>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        analytics.MapGet("/attribution-quality", GetAnalytics.AttributionQualityAsync)
            .WithName("GetAttributionQuality")
            .WithSummary("The deterministic, probabilistic and unmatched split.")
            .WithDescription(
                "How many installs were matched with certainty, how many were guessed and at what "
                + "mean confidence, and how many were not matched at all. The unmatched share is "
                + "published rather than hidden: a measurement product that only shows what it "
                + "caught cannot be checked, and this number is the argument against the commercial "
                + "measurement partners rather than a footnote.")
            .Produces<AttributionQualityResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        analytics.MapGet("/export", ExportAnalytics.HandleAsync)
            .WithName("ExportAnalytics")
            .WithSummary("A report as a CSV or Parquet download.")
            .WithDescription(
                "Streams the report rather than buffering it, so a two year breakdown is a download "
                + "and not an outage. The report is timeseries, breakdown or attribution_quality, and the "
                + "format is csv or parquet. The default is timeseries as csv; an unknown name is a "
                + "validation error. CSV has no lists, so the conversion values of a breakdown are one "
                + "text there, for example EUR=120.5000;unknown=3.0000.")
            .Produces(StatusCodes.Status200OK, contentType: "text/csv")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        analytics.MapGet("/stream", StreamAnalytics.Handle)
            .WithName("StreamAnalytics")
            .WithSummary("A live view of the window over Server-Sent Events.")
            .WithDescription(
                "Emits a snapshot whenever the totals move and a heartbeat when they do not. The "
                + "click stream is written by the edge process, so this polls the analytics store "
                + "rather than forwarding an in-process event; the shape is already a stream of "
                + "snapshots, so replacing the poll with a subscription later changes nothing a "
                + "client can see.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        RouteGroupBuilder exports = app.MapGroup("/api/v1/exports")
            .WithTags("Analytics");

        exports.MapGet("/tenant", ExportTenantData.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .WithName("ExportTenantData")
            .WithSummary("Everything the engine holds for this tenant, as one archive.")
            .WithDescription(
                "GDPR article 20 portability and the DORA article 30 exit plan are the same feature, "
                + "and this is it: newline delimited JSON per table in a ZIP, streamed straight out "
                + "of the database. Credential material — key hashes, webhook secrets, account "
                + "hashes — is never included, and the manifest says so explicitly rather than "
                + "leaving the gap to be discovered.")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .ProducesProblem(StatusCodes.Status404NotFound);

        RouteGroupBuilder privacy = app.MapGroup("/api/v1/privacy")
            .WithTags("Analytics");

        privacy.MapDelete("/installs/{install_id}", EraseInstallData.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("EraseInstallData")
            .WithSummary("Erases every record tied to one installation identifier (GDPR Art. 17).")
            .WithDescription(
                "Removes attributions, installation records and SDK event rows belonging to the "
                + "given install_id within the authenticated caller's tenant. The administrative audit "
                + "entry records only aggregate counts and never writes the install_id. An identifier with white space, "
                + "a control character or a slash (%2F), and one with more than 512 characters, is refused: the SDK "
                + "routes do not store such an installation.")
            .Produces<InstallErasureResponse>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }
}
