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
    /// <summary>When an export ends before its file is complete, besides its longest time.</summary>
    private const string EarlyEndOfAnExport =
        "It also closes it for a client that reads the answer very slowly. The same happens when the key is revoked or expires, "
        + "when the token of a person expires, or when the tenant is not active anymore. The file is then not complete.";

    /// <summary>What the filters do to the numbers that are not clicks.</summary>
    private const string FiltersOfTheTotals =
        "A click has the platform of the browser, and an installation and its conversions have the platform of the app. "
        + "With `link_id` or `campaign_id`, a conversion counts when its installation is attributed to one of these short "
        + "links, and when it is not older than the click. Only the single events can tell this, and the control plane "
        + "keeps them for 30 days by default (`Kyberware:Privacy:Retention:RawDays`), so older conversions are missing then.";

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
            .WithSummary("Counts the clicks, the installations, and the conversions over time.")
            .WithDescription(
                "The clicks of crawlers count only with `include_bots=true`. "
                + FiltersOfTheTotals)
            .Produces<TimeSeriesResponse>(StatusCodes.Status200OK, "application/json");

        analytics.MapGet("/breakdown", GetAnalytics.BreakdownAsync)
            .WithName("GetAnalyticsBreakdown")
            .WithSummary("Groups the clicks by one dimension, for example by country.")
            .WithDescription(
                "The row with the most clicks is the first one. The installations and the conversion values belong to the "
                + "clicks of the period, also when they came after it.")
            .Produces<BreakdownResponse>(StatusCodes.Status200OK, "application/json");

        analytics.MapGet("/funnels", GetAnalytics.FunnelAsync)
            .WithName("GetAnalyticsFunnel")
            .WithSummary("Counts the clicks, the installations, the attributed installations, and the conversions.")
            .WithDescription(
                "The answer has the totals of the period, and the conversions divided by the clicks in `conversion_rate`. "
                + FiltersOfTheTotals)
            .Produces<FunnelSummary>(StatusCodes.Status200OK, "application/json");

        analytics.MapGet("/attribution-quality", GetAnalytics.AttributionQualityAsync)
            .WithName("GetAttributionQuality")
            .WithSummary("Counts how the control plane matched the installations with clicks.")
            .WithDescription(
                "The answer has the number of the deterministic matches, the number of the probabilistic ones with their mean "
                + "confidence, and the number of the installations without a match.")
            .Produces<AttributionQualityResponse>(StatusCodes.Status200OK, "application/json");

        analytics.MapGet("/export", ExportAnalytics.HandleAsync)
            .WithName("ExportAnalytics")
            .WithSummary("Downloads a report as a CSV or Parquet file.")
            .WithDescription(
                "A parameter that the report does not use gives `400`: `grain` is only for the report `timeseries`, and "
                + "`dimension` and `limit` are only for `breakdown`. `country` and `include_bots` are not for "
                + "`attribution_quality`.\n\n"
                + "CSV has no lists, so the conversion values of a breakdown are one text there, for example "
                + "`EUR=120.5000;unknown=3.0000`. The column `values_truncated` is `true` when `values` does not have all amounts of "
                + "the row, and empty otherwise.\n\n"
                + "A tenant can have one export at the same time, until its answer ends. The next one gets `429` with the type "
                + "`rate-limited` and `Retry-After`. When other tenants use all places, a request waits up to 30 seconds before it "
                + "gets this answer.\n\n"
                + "The control plane closes the connection when the answer is not complete after 15 minutes. " + EarlyEndOfAnExport)
            .Produces<Stream>(StatusCodes.Status200OK, "text/csv", "application/vnd.apache.parquet");

        analytics.MapGet("/stream", StreamAnalytics.Handle)
            .WithName("StreamAnalytics")
            .WithSummary("Sends the totals of a period each time they change.")
            .WithDescription(
                "The answer is a stream of Server-Sent Events. The data of an event `snapshot` is the answer of `GET "
                + "/api/v1/analytics/funnels`, as JSON. An event `heartbeat` has no data, and it says that the totals did not "
                + "change. Without `to`, the period moves with the clock. A stream ends after 30 minutes: then connect again. It also "
                + "ends when the key is revoked or expires, when the token of a person expires, and when the tenant is not active "
                + "anymore. The interval is the time from the end of one count to the start of the next one. "
                + "A tenant can have 10 streams at the same time. The next one gets `429` with the type `too-many-streams`.")
            .Produces<string>(StatusCodes.Status200OK, "text/event-stream");

        RouteGroupBuilder exports = app.MapGroup("/api/v1/exports")
            .WithTags("Analytics");

        exports.MapGet("/tenant", ExportTenantData.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .WithName("ExportTenantData")
            .WithSummary("Downloads the data of the tenant as a ZIP archive.")
            .WithDescription(
                "The archive has a file with newline-delimited JSON for each kind of data, for example for a request about "
                + "GDPR article 20 (data portability). `manifest.json` has the version of the layout, the number of the lines "
                + "in each file, and a list of what is not in the archive, for example the hashes of the keys and the secrets "
                + "of the webhooks.\n\n"
                + "A tenant can have one export at the same time, until its answer ends. The next one gets `429` with the type "
                + "`rate-limited` and `Retry-After`. When other tenants use all places, a request waits up to 30 seconds before it "
                + "gets this answer.\n\n"
                + "The control plane closes the connection when the archive is not complete after 30 minutes. " + EarlyEndOfAnExport)
            .Produces<Stream>(StatusCodes.Status200OK, "application/zip")
            .ProducesProblem(StatusCodes.Status404NotFound);

        RouteGroupBuilder privacy = app.MapGroup("/api/v1/privacy")
            .WithTags("Analytics");

        privacy.MapDelete("/installs/{install_id}", EraseInstallData.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("EraseInstallData")
            .WithSummary("Erases the data of one installation (GDPR article 17).")
            .WithDescription(
                "The control plane deletes the installation, its attributions, and its events. The audit log gets only the "
                + "numbers, and not the `install_id`. An `install_id` with white space, a control character, or a slash "
                + "(`%2F`) is refused, and so is one with more than 512 characters: the SDK routes do not store such an "
                + "installation.")
            .Produces<InstallErasureResponse>(StatusCodes.Status200OK, "application/json");

        return app;
    }
}
