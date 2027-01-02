using System.CommandLine;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>
/// <c>kyberware stats export</c>: saves a report of a period (time series, breakdown or attribution quality) as
/// the CSV or Parquet file the server writes, or copies it to standard output with <c>-o -</c>.
/// </summary>
/// <remarks>
/// <para>
/// The file holds the server's bytes unchanged (UTF-8 without a byte order mark, CR LF), saved through a temporary
/// file that replaces the target only when the whole body arrived. CSV may go to standard output: to a pipe or a
/// file as sent, to a terminal as terminal-safe text, because keys come from link rules and visitors' requests.
/// Parquet never goes to a terminal.
/// </para>
/// <para>
/// A download is never split: a period that starts more than 30 days ago is exported in whole UTC days and ends at
/// the start of today, and a warning says how to export the rest. The request is sent once; a rate limit is not
/// waited out.
/// </para>
/// </remarks>
internal static class StatsExportCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Save a report of a period as a CSV or Parquet file.";

    /// <summary>The most rows <c>--limit</c> may ask for, and the rows that the server gives without it.</summary>
    public const int MaxLimit = AnalyticsLimits.MaxExportRows;

    /// <summary>How long the body may send nothing before the download stops.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);

    /// <summary>The media type of a CSV report.</summary>
    private const string CsvMediaType = "text/csv";

    /// <summary>The media type of a Parquet report.</summary>
    private const string ParquetMediaType = "application/vnd.apache.parquet";

    /// <summary>What is written to standard output, for the failure text.</summary>
    private const string Thing = "report";

    /// <summary>Builds <c>kyberware stats export</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        ExportSymbols symbols = new(
            StatsOptions.Report(),
            StatsOptions.ExportDimension(),
            StatsOptions.ExportGrain(),
            StatsOptions.ExportLimit(),
            StatsOptions.Format(),
            StatsOptions.File(),
            StatsOptions.Force(),
            new AnalyticsOptions(window: true, filters: true));
        Command command = new("export", Description);
        command.Options.Add(symbols.Report);
        command.Options.Add(symbols.Dimension);
        command.Options.Add(symbols.Grain);
        command.Options.Add(symbols.Limit);
        command.Options.Add(symbols.Format);
        command.Options.Add(symbols.File);
        command.Options.Add(symbols.Force);
        symbols.Analytics.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, parse, symbols, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Runs the command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="symbols">The options.</param>
    /// <param name="cancellationToken">Cancels the request and the copy.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, ParseResult parse, ExportSymbols symbols, CancellationToken cancellationToken)
    {
        // Read before the period, so a default period that ends now never starts before now − 30 days.
        DateTimeOffset now = context.Now;
        AnalyticsOptions options = symbols.Analytics;
        TimeWindow window = options.ReadWindow(parse, context);
        ExportRequest request = ReadRequest(context, parse, symbols);
        AnalyticsFilterInput input = options.ReadFilterInput(parse);
        TimeZoneInfo zone = context.LocalTimeZone;
        StatsPlan plan = request.Report == StatsExportNames.Quality
            ? StatsPlan.Exact(window)
            : StatsPlan.ForExport(window, now, zone);
        string path = request.File
            ?? StatsExportNames.Default(request.Report, request.Grain, request.Dimension, plan, zone, request.Format);
        if (!request.ToStandardOutput)
        {
            LocalFiles.CheckTarget(path, request.Force);
        }

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile, noticesToStandardError: request.ToStandardOutput);
        AnalyticsFilter filter = await options.ResolveFilterAsync(input, api, cancellationToken);

        // With -o - standard output carries the report alone, so every line goes to standard error.
        IOutputWriter notices = request.ToStandardOutput
            ? new OutputWriter(context.Stderr, context.Stderr, OutputFormat.Table)
            : context.Output;
        WriteNotices(notices, request, plan, filter, zone);

        bool csv = request.Format == StatsExportNames.Csv;
        string mediaType = csv ? CsvMediaType : ParquetMediaType;
        await using ApiDownload download = await OpenAsync(api, Query(request, plan, filter), mediaType, cancellationToken);
        if (!string.Equals(download.MediaType, mediaType, StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException(
                csv ? "The server did not answer with a CSV file." : "The server did not answer with a Parquet file.",
                ExitCodes.ServerError,
                "Run the command again with --verbose to see the answer.");
        }

        if (request.ToStandardOutput)
        {
            // No progress and no status line: standard output holds the report alone.
            await using Stream standardOutput = context.OpenStandardOutput();
            await LocalFiles.CopyToStandardOutputAsync(
                download.Body,
                standardOutput,
                Thing,
                terminalText: csv && !context.Environment.IsOutputRedirected,
                null,
                IdleTimeout,
                cancellationToken);
            return ExitCodes.Success;
        }

        long bytes;
        using (DownloadProgress progress = new(context.Stderr, show: !context.Environment.IsErrorRedirected, context.Clock))
        {
            bytes = await LocalFiles.WriteStreamAsync(path, download.Body, request.Force, progress, IdleTimeout, cancellationToken);
        }

        WriteResult(context, request, plan, filter, path, bytes);
        return ExitCodes.Success;
    }

    /// <summary>
    /// The checks of the export's own options, in order, without any request: the report, the dimension, the grain,
    /// the limit, the filters the quality report refuses, the format, the file name and standard output.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="symbols">The options.</param>
    /// <returns>What to export.</returns>
    /// <exception cref="CliException">A usage error (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static ExportRequest ReadRequest(CliContext context, ParseResult parse, ExportSymbols symbols)
    {
        string? dimensionText = parse.GetValue(symbols.Dimension);
        string report = StatsExportNames.ParseReport(parse.GetValue(symbols.Report), dimensionText is not null);

        StatsDimension? dimension = dimensionText is null ? null : StatsDimension.Parse(dimensionText);
        if (dimension is not null && report != StatsExportNames.Breakdown)
        {
            throw new CliException(
                "--dimension works only with the breakdown report: leave it out, or use --report breakdown.",
                ExitCodes.Usage);
        }

        if (dimension is null && report == StatsExportNames.Breakdown)
        {
            throw new CliException("The breakdown report needs --dimension, for example --dimension channel.", ExitCodes.Usage);
        }

        string? grainText = parse.GetValue(symbols.Grain);
        string? grain = grainText is null ? null : StatsGrain.Parse(grainText);
        if (grain is not null && report != StatsExportNames.TimeSeries)
        {
            throw new CliException(
                "--grain works only with the timeseries report: leave it out, or use --report timeseries.",
                ExitCodes.Usage);
        }

        int? limit = parse.GetValue(symbols.Limit);
        if (limit is < 1 or > MaxLimit)
        {
            throw new CliException("--limit must be between 1 and 100000.", ExitCodes.Usage);
        }

        if (limit is not null && report != StatsExportNames.Breakdown)
        {
            throw new CliException(
                "--limit works only with the breakdown report: leave it out, or use --report breakdown.",
                ExitCodes.Usage);
        }

        if (report == StatsExportNames.Quality)
        {
            if (parse.GetValue(symbols.Analytics.Country) is not null)
            {
                throw new CliException(
                    "--country does not apply to the quality report: it counts installs, which carry no country. Leave --country out.",
                    ExitCodes.Usage);
            }

            if (parse.GetValue(symbols.Analytics.IncludeBots))
            {
                throw new CliException(
                    "--include-bots does not apply to the quality report: it counts installs, and bots only click. Leave --include-bots out.",
                    ExitCodes.Usage);
            }
        }

        string? file = parse.GetValue(symbols.File);
        string format = StatsExportNames.ResolveFormat(parse.GetValue(symbols.Format), file);
        if (file is not null && string.IsNullOrWhiteSpace(file))
        {
            throw new CliException(
                "Name the file with -o, or leave -o out to save the report under its default name.",
                ExitCodes.Usage);
        }

        bool toStandardOutput = string.Equals(file, LocalFiles.StandardStream, StringComparison.Ordinal);
        if (toStandardOutput && context.IsMachineFormat)
        {
            throw new CliException(
                "-o - writes the report to standard output, so it cannot be combined with --json or --output.",
                ExitCodes.Usage);
        }

        if (toStandardOutput && format == StatsExportNames.Parquet && !context.Environment.IsOutputRedirected)
        {
            throw new CliException("Parquet bytes would garble the terminal. Save them with -o <file>.", ExitCodes.Usage);
        }

        return new ExportRequest(
            report,
            dimension,
            report == StatsExportNames.TimeSeries ? grain ?? StatsGrain.Day : null,
            limit,
            format,
            file,
            toStandardOutput,
            parse.GetValue(symbols.Force));
    }

    /// <summary>
    /// The notes before the request: counted in whole UTC days, an old period too short for days, an export that
    /// ends at the start of today, and for the time series what <c>--country</c>, <c>--link</c> and <c>--template</c> can miss, for
    /// the breakdown what the raw retention leaves out. The CLI does not read the file, so nothing is said about
    /// its rows.
    /// </summary>
    /// <param name="notices">Where the lines go: standard error with <c>-o -</c>.</param>
    /// <param name="request">What is exported.</param>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="zone">The local time zone.</param>
    private static void WriteNotices(IOutputWriter notices, ExportRequest request, StatsPlan plan, AnalyticsFilter filter, TimeZoneInfo zone)
    {
        if (plan.UtcDays)
        {
            notices.Info(StatsNotices.UtcDays);
        }

        if (plan.ShortOldPeriod)
        {
            notices.Warning(StatsNotices.ShortOldPeriod);
        }

        if (plan.EndsEarly)
        {
            notices.Warning(StatsNotices.EndsEarly(plan.Counted.To, zone));
        }

        if (!plan.UtcDays)
        {
            return;
        }

        if (request.Report == StatsExportNames.TimeSeries)
        {
            if (filter.Country is not null)
            {
                notices.Warning(StatsNotices.CountryOldClicks);
            }

            if (filter.LinkId is not null || filter.CampaignId is not null)
            {
                notices.Warning(StatsNotices.LinkOldConversions);
            }
        }
        else if (request.Dimension is { } dimension)
        {
            notices.Warning(dimension.HasDailyTotals ? StatsNotices.BreakdownInstalls : StatsNotices.RawDimension(dimension));
        }
    }

    /// <summary>
    /// The query of the export: the period and the filters, then <c>report</c>, <c>format</c>, and
    /// <c>dimension</c> and a given <c>limit</c> for a breakdown or <c>grain</c> for a time series. The server refuses a
    /// parameter that the report does not use. For the quality report that includes <c>include_bots</c>, which
    /// <c>--platform bot</c> sets.
    /// </summary>
    /// <param name="request">What is exported.</param>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <returns>The query parameters, in order.</returns>
    private static Dictionary<string, string?> Query(ExportRequest request, StatsPlan plan, AnalyticsFilter filter)
    {
        Dictionary<string, string?> query = filter.ToQuery(plan.Counted, clicks: request.Report != StatsExportNames.Quality);
        query["report"] = request.Report;
        query["format"] = request.Format;
        if (request.Dimension is { } dimension)
        {
            query["dimension"] = dimension.ApiName;
        }

        if (request.Grain is { } grain)
        {
            query["grain"] = grain;
        }

        if (request.Limit is int limit)
        {
            query["limit"] = StatsFormat.Raw(limit);
        }

        return query;
    }

    /// <summary>Sends the export request, waits out a rate limit, and maps the other refusals.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="query">The query parameters.</param>
    /// <param name="mediaType">The media type of the file.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The download, which the caller disposes.</returns>
    private static async Task<ApiDownload> OpenAsync(
        KyberwareApiClient api,
        Dictionary<string, string?> query,
        string mediaType,
        CancellationToken cancellationToken)
    {
        try
        {
            // The type of an error too: without it, 1.0.0-a3 leaves the trace_id out, and nothing says that the server is too old.
            return await ApiDownload.GetAsync(
                api, AnalyticsApi.Export, query, mediaType + ", application/problem+json", cancellationToken, retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ReadAnalytics(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 400)
        {
            throw ProblemTranslator.WithInformativeDetail(ex);
        }
    }

    /// <summary>
    /// Writes what was saved: <c>✓ Saved the &lt;what&gt; for &lt;period&gt; to &lt;path&gt; (&lt;size&gt;).</c> in the
    /// table format, the result document in the machine formats.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="request">What was exported.</param>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="path">The file.</param>
    /// <param name="bytes">The size of the file.</param>
    private static void WriteResult(CliContext context, ExportRequest request, StatsPlan plan, AnalyticsFilter filter, string path, long bytes)
    {
        IOutputWriter output = context.Output;
        StatsExportResult result = new()
        {
            Report = request.Report,
            Dimension = request.Dimension?.ApiName,
            Grain = request.Grain,
            Format = request.Format,
            File = path,
            Bytes = bytes,
            From = plan.Counted.From.ToUniversalTime(),
            To = plan.Counted.To.ToUniversalTime(),
            UtcDays = plan.UtcDays ? true : null,
            Filters = StatsFilters.From(filter),
        };
        switch (output.Format)
        {
            case OutputFormat.Json or OutputFormat.Yaml:
                output.WriteObject(result);
                break;
            case OutputFormat.Csv:
                output.WriteList<StatsExportResult>([result], ExportColumns.Csv());
                break;
            default:
                string what = request.Report switch
                {
                    StatsExportNames.TimeSeries => "time series by " + request.Grain,
                    StatsExportNames.Breakdown => "breakdown by " + request.Dimension?.Singular,
                    _ => "attribution quality",
                };
                output.Success(
                    "Saved the " + what + " for " + StatsScope.Period(plan.Counted, plan.UtcDays, context.LocalTimeZone)
                    + " to " + path + " (" + DisplayFormat.Bytes(bytes) + ").");
                break;
        }
    }

    /// <summary>The options of the command.</summary>
    /// <param name="Report"><c>--report</c>.</param>
    /// <param name="Dimension"><c>--dimension</c>.</param>
    /// <param name="Grain"><c>--grain</c>.</param>
    /// <param name="Limit"><c>--limit</c>.</param>
    /// <param name="Format"><c>--format</c>.</param>
    /// <param name="File"><c>-o, --file</c>.</param>
    /// <param name="Force"><c>--force</c>.</param>
    /// <param name="Analytics">The period and filter options.</param>
    private sealed record ExportSymbols(
        Option<string?> Report,
        Option<string?> Dimension,
        Option<string?> Grain,
        Option<int?> Limit,
        Option<string?> Format,
        Option<string?> File,
        Option<bool> Force,
        AnalyticsOptions Analytics);

    /// <summary>What to export, after the checks.</summary>
    /// <param name="Report">The API name of the report.</param>
    /// <param name="Dimension">The dimension of a breakdown, or <see langword="null"/>.</param>
    /// <param name="Grain">The grain of a time series, or <see langword="null"/>.</param>
    /// <param name="Limit">The most rows of a breakdown, or <see langword="null"/> for as many as the server gives.</param>
    /// <param name="Format">The file format.</param>
    /// <param name="File">The value of <c>-o</c>, or <see langword="null"/> for the default name.</param>
    /// <param name="ToStandardOutput">Whether the report goes to standard output (<c>-o -</c>).</param>
    /// <param name="Force">Whether an existing file may be replaced.</param>
    private sealed record ExportRequest(
        string Report,
        StatsDimension? Dimension,
        string? Grain,
        int? Limit,
        string Format,
        string? File,
        bool ToStandardOutput,
        bool Force);
}
