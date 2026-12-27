using System.Globalization;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Commands;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The reads of the statistics commands: the workspace of the heading and the analytics reports, one
/// <c>GET</c> per part of a counting plan, one after another. Nothing is written and no
/// <c>Idempotency-Key</c> is sent.
/// </summary>
/// <remarks>
/// Every read waits out a rate limit (<c>retryOnRateLimit</c>): statistics are often read in loops, against a
/// limit the server shares with every other unclassified route. A 403 is <see cref="AccessDenied.ReadAnalytics"/>;
/// a 400 of the breakdown shows the server's detail (<see cref="ProblemTranslator.WithInformativeDetail"/>), a 400
/// of the other reports is translated as usual; everything else propagates.
/// </remarks>
internal sealed class StatsReader
{
    /// <summary>
    /// The rows a breakdown asks for per part: the most that the server gives. A part that returns this many may have
    /// been cut.
    /// </summary>
    public const int BreakdownFetchLimit = AnalyticsLimits.MaxBreakdownRows;

    /// <summary>The message of a time series without its totals.</summary>
    internal const string SeriesWithoutTotals = "A time series without totals that this version of the Kyberware CLI cannot read.";

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Creates the reader.</summary>
    /// <param name="api">The API client.</param>
    public StatsReader(KyberwareApiClient api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <summary>
    /// Reads the workspace for the heading (<c>GET /api/v1/tenants/me</c>); a key that may not read it, or a
    /// server that does not find it, leaves the heading without the workspace.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The workspace, or <see langword="null"/> after a 403 or a 404.</returns>
    /// <exception cref="KyberwareApiException">Any other error answer, a 401 included.</exception>
    /// <exception cref="CliException">The server could not be reached, or its answer could not be read.</exception>
    public async Task<TenantResponse?> WorkspaceAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _api.GetAsync<TenantResponse>(AuthCommands.TenantPath, null, cancellationToken, retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 403 or 404)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the time series of a plan: <c>GET /api/v1/analytics/timeseries</c> per part, with the grain; the
    /// buckets and totals merged.
    /// </summary>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="grain">The grain (<see cref="StatsGrain"/>).</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The series.</returns>
    /// <exception cref="CliException">
    /// The key may not read statistics (exit code <see cref="ExitCodes.Unauthorized"/>), or an answer has no totals
    /// (exit code <see cref="ExitCodes.ServerError"/>, with <see cref="KyberwareApiClient.VersionHint"/>).
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other error answer.</exception>
    public async Task<StatsSeries> TimeSeriesAsync(StatsPlan plan, AnalyticsFilter filter, string grain, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(grain);

        List<IReadOnlyList<TimeSeriesPoint>> points = [];
        List<FunnelSummary> totals = [];
        foreach (TimeWindow part in plan.Parts)
        {
            Dictionary<string, string?> query = filter.ToQuery(part);
            query["grain"] = grain;
            TimeSeriesResponse series = await ReadAsync<TimeSeriesResponse>(AnalyticsApi.TimeSeries, query, informative: false, cancellationToken);
            if (series.Totals is not { } partTotals)
            {
                throw new CliException(SeriesWithoutTotals, ExitCodes.ServerError, KyberwareApiClient.VersionHint);
            }

            points.Add(series.Points);
            totals.Add(partTotals);
        }

        return new StatsSeries(grain, StatsMerge.Points(points), StatsMerge.Funnel(totals), totals);
    }

    /// <summary>Reads the funnel of a plan: <c>GET /api/v1/analytics/funnels</c> per part, merged.</summary>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The totals of the counted period.</returns>
    /// <exception cref="CliException">The key may not read statistics (exit code <see cref="ExitCodes.Unauthorized"/>).</exception>
    /// <exception cref="KyberwareApiException">Any other error answer.</exception>
    public async Task<FunnelSummary> FunnelAsync(StatsPlan plan, AnalyticsFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(filter);

        List<FunnelSummary> parts = [];
        foreach (TimeWindow part in plan.Parts)
        {
            parts.Add(await ReadAsync<FunnelSummary>(AnalyticsApi.Funnels, filter.ToQuery(part), informative: false, cancellationToken));
        }

        return StatsMerge.Funnel(parts);
    }

    /// <summary>
    /// Reads a breakdown of a plan: <c>GET /api/v1/analytics/breakdown</c> per part with the dimension and
    /// <c>limit=</c><see cref="BreakdownFetchLimit"/>; the rows merged and ranked.
    /// </summary>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="apiDimension">The API name of the dimension.</param>
    /// <param name="partTotals">
    /// The totals of each part, in the order of the parts, when the caller read them (the summary's time
    /// series); <see langword="null"/> otherwise. With them, rows that add up to less than a part's clicks show
    /// that the server cut them.
    /// </param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The breakdown.</returns>
    /// <exception cref="CliException">
    /// The key may not read statistics (exit code <see cref="ExitCodes.Unauthorized"/>), or the server refused the
    /// parameters (its detail shown, exit code <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other error answer.</exception>
    public async Task<StatsBreakdown> BreakdownAsync(
        StatsPlan plan,
        AnalyticsFilter filter,
        string apiDimension,
        IReadOnlyList<FunnelSummary>? partTotals,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(apiDimension);

        List<IReadOnlyList<BreakdownRow>> parts = [];
        bool complete = true;
        for (int i = 0; i < plan.Parts.Count; i++)
        {
            Dictionary<string, string?> query = filter.ToQuery(plan.Parts[i]);
            query["dimension"] = apiDimension;
            query["limit"] = BreakdownFetchLimit.ToString(CultureInfo.InvariantCulture);
            BreakdownResponse breakdown = await ReadAsync<BreakdownResponse>(AnalyticsApi.Breakdown, query, informative: true, cancellationToken);
            IReadOnlyList<BreakdownRow> rows = breakdown.Rows;
            if (rows.Count >= BreakdownFetchLimit
                || (partTotals is not null && i < partTotals.Count && rows.Sum(row => row.Clicks) < partTotals[i].Clicks))
            {
                complete = false;
            }

            parts.Add(rows);
        }

        return new StatsBreakdown(apiDimension, StatsMerge.Breakdown(parts), complete);
    }

    /// <summary>
    /// Reads the attribution quality of a period in one request: <c>GET /api/v1/analytics/attribution-quality</c>.
    /// Installs and attributions are never pruned, so the period is never split.
    /// </summary>
    /// <param name="window">The period.</param>
    /// <param name="filter">The filters; the country and the bots are about clicks and are not sent.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The attribution quality.</returns>
    /// <exception cref="CliException">The key may not read statistics (exit code <see cref="ExitCodes.Unauthorized"/>).</exception>
    /// <exception cref="KyberwareApiException">Any other error answer.</exception>
    public Task<AttributionQualityResponse> QualityAsync(TimeWindow window, AnalyticsFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(filter);

        return ReadAsync<AttributionQualityResponse>(
            AnalyticsApi.AttributionQuality,
            filter.ToQuery(window, clicks: false),
            informative: false,
            cancellationToken);
    }

    /// <summary>Sends one read and maps its refusals.</summary>
    /// <typeparam name="T">The type of the answer.</typeparam>
    /// <param name="path">The path.</param>
    /// <param name="query">The query parameters, in order.</param>
    /// <param name="informative">Whether a 400 shows the server's detail next to its field errors.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The answer.</returns>
    private async Task<T> ReadAsync<T>(string path, Dictionary<string, string?> query, bool informative, CancellationToken cancellationToken)
    {
        try
        {
            return await _api.GetAsync<T>(path, query, cancellationToken, retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ReadAnalytics(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 400 && informative)
        {
            throw ProblemTranslator.WithInformativeDetail(ex);
        }
    }
}
