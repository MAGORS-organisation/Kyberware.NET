using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Kyberware.Analytics.Postgres;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Analytics;

/// <summary>
/// The reporting queries.
/// </summary>
/// <remarks>
/// <para>
/// Every handler here goes through <see cref="IClickAnalyticsStore"/> and therefore works
/// identically on the PostgreSQL rollups a self-hoster already has and on a ClickHouse cluster an
/// installation past roughly fifty million events a month moves to. That is the whole of the provider choice as
/// far as the API is concerned: the provider is a configuration value and no endpoint knows which
/// one is behind it.
/// </para>
/// <para>
/// Every query is tenant scoped by the binder and bot-excluded by default. Neither is a per-handler
/// decision; see <see cref="AnalyticsQueryBinder"/> for why.
/// </para>
/// <para>
/// Each handler holds a place of the <see cref="AnalyticsGate"/> during its queries. The report counts for its tenant until the
/// client has the answer.
/// </para>
/// </remarks>
public static class GetAnalytics
{
    /// <summary>
    /// Clicks, installs and conversions over time.
    /// </summary>
    /// <param name="report">The period and the filters.</param>
    /// <param name="grain">The bucket size: <c>hour</c>, <c>day</c>, <c>week</c> or <c>month</c>. Default: <c>day</c>.</param>
    /// <param name="context">The request.</param>
    /// <param name="store">The analytics store.</param>
    /// <param name="gate">Limits how many reports run at the same time.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the buckets and the totals, or a problem document.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static async Task<IResult> TimeSeriesAsync(
        [AsParameters] ReportQuery report,
        [FromQuery(Name = "grain"), DefaultValue(AnalyticsQueryBinder.DefaultGrain)] string? grain,
        HttpContext context,
        IClickAnalyticsStore store,
        AnalyticsGate gate,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(gate);

        AnalyticsQueryBinding binding = AnalyticsQueryBinder.Bind(report, context, timeProvider, grain);

        if (binding.Query is not { } query)
        {
            return binding.Problem!;
        }

        WorkPlace? place = await gate.EnterReportAsync(query.TenantId, cancellationToken);

        if (place is null)
        {
            return AnalyticsGate.TooManyReports();
        }

        context.Response.RegisterForDispose(place);
        IReadOnlyList<TimeSeriesPoint> points = await store.GetTimeSeriesAsync(query, cancellationToken);
        FunnelSummary totals = await store.GetFunnelAsync(query, cancellationToken);
        place.EndSharedPart();

        return TypedResults.Json(
            new TimeSeriesResponse
            {
                Grain = GrainName(query.Grain),
                Points = points,
                Totals = totals,
            },
            AnalyticsJsonContext.Default.TimeSeriesResponse);
    }

    /// <summary>
    /// One dimension of the window, grouped and ranked.
    /// </summary>
    /// <param name="report">The period and the filters.</param>
    /// <param name="dimension">The dimension to group by, for example <c>country</c>. The error for a wrong name lists all names.</param>
    /// <param name="limit">The most rows.</param>
    /// <param name="context">The request.</param>
    /// <param name="store">The analytics store.</param>
    /// <param name="gate">Limits how many reports run at the same time.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the rows, or a problem document.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static async Task<IResult> BreakdownAsync(
        [AsParameters] ReportQuery report,

        // Its type permits null: otherwise the framework refuses a request without it, and nothing lists the names.
        [FromQuery(Name = "dimension"), Required] string? dimension,
        [FromQuery(Name = "limit"), Range(1, AnalyticsLimits.MaxBreakdownRows), DefaultValue(AnalyticsLimits.DefaultBreakdownRows)] int? limit,
        HttpContext context,
        IClickAnalyticsStore store,
        AnalyticsGate gate,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(gate);

        if (!AnalyticsQueryBinder.TryResolveDimension(dimension, out string resolved, out IResult? problem))
        {
            return problem!;
        }

        AnalyticsQueryBinding binding = AnalyticsQueryBinder.Bind(
            report,
            context,
            timeProvider,
            limit: limit ?? AnalyticsLimits.DefaultBreakdownRows);

        if (binding.Query is not { } query)
        {
            return binding.Problem!;
        }

        WorkPlace? place = await gate.EnterReportAsync(query.TenantId, cancellationToken);

        if (place is null)
        {
            return AnalyticsGate.TooManyReports();
        }

        context.Response.RegisterForDispose(place);
        IReadOnlyList<BreakdownRow> rows = await store.GetBreakdownAsync(query, resolved, cancellationToken);
        place.EndSharedPart();

        return TypedResults.Json(
            new BreakdownResponse
            {
                Dimension = resolved,
                Rows = rows,
            },
            AnalyticsJsonContext.Default.BreakdownResponse);
    }

    /// <summary>
    /// Handles the funnel report: clicks to installs to attributed installs to conversions.
    /// </summary>
    /// <param name="report">The period and the filters.</param>
    /// <param name="context">The request.</param>
    /// <param name="store">The analytics store.</param>
    /// <param name="gate">Limits how many reports run at the same time.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the summary, or a problem document.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static async Task<IResult> FunnelAsync(
        [AsParameters] ReportQuery report,
        HttpContext context,
        IClickAnalyticsStore store,
        AnalyticsGate gate,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(gate);

        AnalyticsQueryBinding binding = AnalyticsQueryBinder.Bind(report, context, timeProvider);

        if (binding.Query is not { } query)
        {
            return binding.Problem!;
        }

        WorkPlace? place = await gate.EnterReportAsync(query.TenantId, cancellationToken);

        if (place is null)
        {
            return AnalyticsGate.TooManyReports();
        }

        context.Response.RegisterForDispose(place);
        FunnelSummary summary = await store.GetFunnelAsync(query, cancellationToken);
        place.EndSharedPart();

        return TypedResults.Json(summary, AnalyticsJsonContext.Default.FunnelSummary);
    }

    /// <summary>
    /// Handles the attribution quality report — the deterministic, probabilistic and unmatched
    /// split with the mean confidence of the guesses.
    /// </summary>
    /// <param name="from">Start of the period, at most 731 days before the end. Default: 30 days before the end.</param>
    /// <param name="to">End of the period. The period does not include this instant. Default: now.</param>
    /// <param name="linkId">Only this short link.</param>
    /// <param name="campaignId">Only the short links that this campaign has now.</param>
    /// <param name="platform">Only this platform: <c>ios</c>, <c>android</c>, <c>desktop</c>, <c>other</c>, <c>bot</c> or <c>unknown</c>.</param>
    /// <param name="context">The request.</param>
    /// <param name="store">The analytics store.</param>
    /// <param name="gate">Limits how many reports run at the same time.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the split, or a problem document.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static async Task<IResult> AttributionQualityAsync(
        [FromQuery(Name = "from")] DateTimeOffset? from,
        [FromQuery(Name = "to")] DateTimeOffset? to,
        [FromQuery(Name = "link_id")] string? linkId,
        [FromQuery(Name = "campaign_id")] Guid? campaignId,
        [FromQuery(Name = "platform")] string? platform,
        HttpContext context,
        IClickAnalyticsStore store,
        AnalyticsGate gate,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(gate);

        AnalyticsQueryBinding binding = AnalyticsQueryBinder.Bind(
            new ReportQuery(from, to, linkId, campaignId, null, platform, null),
            context,
            timeProvider);

        if (binding.Query is not { } query)
        {
            return binding.Problem!;
        }

        WorkPlace? place = await gate.EnterReportAsync(query.TenantId, cancellationToken);

        if (place is null)
        {
            return AnalyticsGate.TooManyReports();
        }

        context.Response.RegisterForDispose(place);
        IReadOnlyList<MatchTypeSummary> rows = await store.GetMatchTypesAsync(query, cancellationToken);
        place.EndSharedPart();

        return TypedResults.Json(
            AttributionQuality.From(rows),
            AnalyticsJsonContext.Default.AttributionQualityResponse);
    }

    /// <summary>Wire name of a bucket size.</summary>
    /// <param name="grain">The grain.</param>
    /// <returns>The name, as it appears in the request and in the response.</returns>
    internal static string GrainName(TimeGrain grain) => grain switch
    {
        TimeGrain.Hour => "hour",
        TimeGrain.Week => "week",
        TimeGrain.Month => "month",
        _ => "day",
    };
}
