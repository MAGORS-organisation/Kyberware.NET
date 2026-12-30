using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Kyberware.Analytics.Postgres;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Ports;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Analytics;

/// <summary>
/// <c>GET /api/v1/analytics/export</c> — a report as a downloadable file.
/// </summary>
/// <remarks>
/// <para>
/// The formats come from <see cref="IAnalyticsExporter"/>, which is registered once per format, so
/// this handler picks by name rather than switching on a string of its own. Both shipped exporters
/// take an already materialised report rather than a query, and that is the important property: the
/// store decides what a tenant may see, and an exporter must never become a second way to ask.
/// </para>
/// <para>
/// The rows of the report are in memory, because a client that reads slowly must not hold a database connection. The file
/// is not: the exporter writes it to the response in parts. A tenant can have one export at a time, and a replica some of them
/// (<see cref="AnalyticsGate"/>). <see cref="ExportAnswer"/> ends an export whose client is too slow.
/// </para>
/// </remarks>
public static class ExportAnalytics
{
    /// <summary>Report name of the time series export.</summary>
    public const string TimeSeriesReport = "timeseries";

    /// <summary>Report name of the dimensional breakdown export.</summary>
    public const string BreakdownReport = "breakdown";

    /// <summary>Report name of the attribution quality export.</summary>
    public const string AttributionQualityReport = "attribution_quality";

    /// <summary>The longest time for the file of one export.</summary>
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(15);

    /// <summary>Every report name this endpoint can export.</summary>
    public static IReadOnlyList<string> Reports { get; } =
    [
        TimeSeriesReport,
        BreakdownReport,
        AttributionQualityReport,
    ];

    /// <summary>
    /// A report as a CSV or Parquet download.
    /// </summary>
    /// <param name="report">The report: <c>timeseries</c>, <c>breakdown</c> or <c>attribution_quality</c>. Default: <c>timeseries</c>.</param>
    /// <param name="format">The format of the file: <c>csv</c> or <c>parquet</c>. Default: <c>csv</c>.</param>
    /// <param name="period">The period and the filters.</param>
    /// <param name="grain">The bucket size of a time series: <c>hour</c>, <c>day</c>, <c>week</c> or <c>month</c>. Default: <c>day</c>.</param>
    /// <param name="dimension">The dimension of a breakdown, for example <c>country</c>. A breakdown needs it. The error for a wrong name lists all names.</param>
    /// <param name="limit">The most rows of a breakdown.</param>
    /// <param name="context">The request.</param>
    /// <param name="store">The analytics store.</param>
    /// <param name="gate">Limits how many reports and exports run at the same time.</param>
    /// <param name="credentials">Says if the credential of the request is still valid.</param>
    /// <param name="exporters">Every registered exporter.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the file, or a problem document.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static async Task<IResult> HandleAsync(
        [FromQuery(Name = "report"), DefaultValue(TimeSeriesReport)] string? report,
        [FromQuery(Name = "format"), DefaultValue(AnalyticsExportFormats.Csv)] string? format,
        [AsParameters] ReportQuery period,
        [FromQuery(Name = "grain")] string? grain,
        [FromQuery(Name = "dimension")] string? dimension,
        [FromQuery(Name = "limit"), Range(1, AnalyticsLimits.MaxExportRows)] int? limit,
        HttpContext context,
        IClickAnalyticsStore store,
        AnalyticsGate gate,
        LiveCredential credentials,
        IEnumerable<IAnalyticsExporter> exporters,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(exporters);
        ArgumentNullException.ThrowIfNull(timeProvider);

        string requested = string.IsNullOrWhiteSpace(report)
            ? TimeSeriesReport
            : report.Trim().ToLowerInvariant().Replace('-', '_');

        if (!Reports.Contains(requested, StringComparer.Ordinal))
        {
            return KyberwareProblemResults.ValidationFailed(
                "The requested report is not one this endpoint can export.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["report"] =
                    [
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Supported reports: {string.Join(", ", Reports)}."),
                    ],
                });
        }

        if (Misplaced(requested, period, grain, dimension, limit) is { Count: > 0 } misplaced)
        {
            return KyberwareProblemResults.ValidationFailed("The report does not use all of the parameters.", misplaced);
        }

        if (!AnalyticsExportFormats.TryResolve(format, out string? normalizedFormat))
        {
            return KyberwareProblemResults.ValidationFailed(
                "The requested file format is not one this endpoint can write.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["format"] =
                    [
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Supported formats: {string.Join(", ", AnalyticsExportFormats.All)}."),
                    ],
                });
        }

        IAnalyticsExporter? exporter = null;

        foreach (IAnalyticsExporter candidate in exporters)
        {
            if (string.Equals(candidate.Format, normalizedFormat, StringComparison.Ordinal))
            {
                exporter = candidate;
                break;
            }
        }

        if (exporter is null)
        {
            return KyberwareProblemResults.DependencyUnavailable(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"No exporter is registered for the '{normalizedFormat}' format."));
        }

        AnalyticsQueryBinding binding = AnalyticsQueryBinder.Bind(
            period,
            context,
            timeProvider,
            grain,
            limit ?? AnalyticsLimits.MaxExportRows);

        if (binding.Query is not { } query)
        {
            return binding.Problem!;
        }

        string resolvedDimension = string.Empty;

        if (string.Equals(requested, BreakdownReport, StringComparison.Ordinal)
            && !AnalyticsQueryBinder.TryResolveDimension(dimension, out resolvedDimension, out IResult? problem))
        {
            return problem!;
        }

        IDisposable? place = await gate.EnterExportAsync(query.TenantId, cancellationToken);

        if (place is null)
        {
            return AnalyticsGate.TooManyExports();
        }

        context.Response.RegisterForDispose(place);

        using IDisposable? queryPlace = await gate.EnterReportAsync(query.TenantId, cancellationToken);

        if (queryPlace is null)
        {
            return AnalyticsGate.TooManyReports();
        }

        // The report is materialised before the response starts, so a query failure is still a
        // problem document rather than a truncated file with a 200 already on the wire.
        IReadOnlyList<TimeSeriesPoint> points = [];
        IReadOnlyList<BreakdownRow> rows = [];
        IReadOnlyList<MatchTypeSummary> matchTypes = [];

        switch (requested)
        {
            case BreakdownReport:
                rows = await store.GetBreakdownAsync(query, resolvedDimension, cancellationToken);
                break;

            case AttributionQualityReport:
                matchTypes = await store.GetMatchTypesAsync(query, cancellationToken);
                break;

            case TimeSeriesReport:
            default:
                points = await store.GetTimeSeriesAsync(query, cancellationToken);
                break;
        }

        string fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"kyberware-{requested.Replace('_', '-')}-{query.From:yyyyMMdd}-{query.To:yyyyMMdd}.{exporter.FileExtension}");

        return ExportAnswer.Create(
            context,
            place,
            MaxDuration,
            credentials,
            timeProvider,
            async (stream, check, token) =>
            {
                // The query took some time.
                await check(token);
                await WriteAsync(exporter, stream, requested, resolvedDimension, points, rows, matchTypes, token);
            },
            exporter.ContentType,
            fileName);
    }

    /// <summary>Finds the parameters that have no effect on the requested report.</summary>
    private static Dictionary<string, string[]> Misplaced(
        string requested,
        ReportQuery period,
        string? grain,
        string? dimension,
        int? limit)
    {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        // An empty text is the same as an absent one, as in each report.
        Check("grain", !string.IsNullOrWhiteSpace(grain), TimeSeriesReport);
        Check("dimension", !string.IsNullOrWhiteSpace(dimension), BreakdownReport);
        Check("limit", limit is not null, BreakdownReport);
        Check("country", !string.IsNullOrWhiteSpace(period.Country), TimeSeriesReport, BreakdownReport);
        Check("include_bots", period.IncludeBots is not null, TimeSeriesReport, BreakdownReport);

        return errors;

        void Check(string name, bool isSent, params string[] reports)
        {
            if (isSent && !reports.Contains(requested, StringComparer.Ordinal))
            {
                errors[name] = ["This parameter is only for the report " + string.Join(" or ", reports) + "."];
            }
        }
    }

    /// <summary>Writes the materialised report through the chosen exporter.</summary>
    private static Task WriteAsync(
        IAnalyticsExporter exporter,
        Stream destination,
        string report,
        string dimension,
        IReadOnlyList<TimeSeriesPoint> points,
        IReadOnlyList<BreakdownRow> rows,
        IReadOnlyList<MatchTypeSummary> matchTypes,
        CancellationToken cancellationToken) => report switch
        {
            BreakdownReport => exporter.WriteBreakdownAsync(destination, dimension, rows, cancellationToken),
            AttributionQualityReport => exporter.WriteMatchTypesAsync(destination, matchTypes, cancellationToken),
            _ => exporter.WriteTimeSeriesAsync(destination, points, cancellationToken),
        };
}
