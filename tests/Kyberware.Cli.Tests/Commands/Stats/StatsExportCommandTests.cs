using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Commands.Stats;

public sealed class StatsExportCommandTests
{
    private const string CsvType = "text/csv; charset=utf-8";

    private const string ParquetType = "application/vnd.apache.parquet";

    private const string DefaultPeriod = "2026-11-05 18:42 to 2026-12-05 18:42";

    private const string UtcDaysInfo =
        "· Counted in whole UTC days: by default Kyberware keeps single clicks for 30 days, and older clicks count only where the server keeps daily totals for them.";

    private const string EndsEarlyWarning =
        "! The report ends at 2026-12-05 01:00 (midnight UTC): a period that starts more than 30 days ago is exported in whole UTC days "
        + "up to the start of today. Export the rest separately with --from 2026-12-05T00:00Z and the same options.";

    private static readonly byte[] TimeSeriesBody = Encoding.UTF8.GetBytes(
        "bucket,clicks,installs,conversions\r\n2026-11-05T00:00:00Z,512,61,7\r\n2026-11-06T00:00:00Z,498,58,9\r\n");

    private static readonly byte[] ParquetBody = [0x50, 0x41, 0x52, 0x31, 0x00, 0x1B, 0xFF, 0x0D, 0x50, 0x41, 0x52, 0x31];

    [Fact]
    public async Task The_time_series_of_the_default_period_is_saved_as_the_server_wrote_it()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType, "kyberware-timeseries-20261105-20261205.csv");
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(TimeSeriesBody, File.ReadAllBytes(path));
        Assert.Equal(
            ["✓ Saved the time series by day for " + DefaultPeriod + " to " + path + " (" + StatsTestSupport.Size(TimeSeriesBody) + ")."],
            cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Equal(
            ["GET /api/v1/analytics/export?" + StatsFixtures.DefaultWindow + "&report=timeseries&format=csv&grain=day"],
            StatsFixtures.RequestLines(cli));
        Assert.Equal("text/csv, application/problem+json", cli.Requests[0].Headers["Accept"]);
        Assert.Empty(Directory.GetFiles(cli.ScratchPath, "*.tmp"));
        StatsFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_saved_file_holds_the_servers_bytes_without_a_byte_order_mark_and_with_its_line_ends()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        byte[] body = Encoding.UTF8.GetBytes("dimension,key,clicks,installs,value\r\ncountry,\u00C5land,3,1,\r\ncountry,'=SUM(A1),2,0,\r\n");
        cli.AnswerDownload(StatsFixtures.ExportPath, body, CsvType);
        string path = Path.Combine(cli.ScratchPath, "countries.csv");

        int exit = await cli.RunAsync("stats", "export", "--dimension", "country", "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        byte[] saved = File.ReadAllBytes(path);
        Assert.Equal(body, saved);
        Assert.NotEqual(0xEF, saved[0]);
    }

    [Fact]
    public async Task A_breakdown_of_an_old_period_is_counted_in_whole_utc_days_as_the_example_of_the_spec()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = Path.Combine(cli.ScratchPath, "kyberware-breakdown-country-20260901-20260930.csv");

        int exit = await cli.RunAsync("stats", "export", "--dimension", "country", "--from", "2026-09-01", "--to", "2026-09-30", "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                UtcDaysInfo,
                "✓ Saved the breakdown by country for 2026-09-01 to 2026-09-30 UTC to " + path + " (" + StatsTestSupport.Size(TimeSeriesBody) + ").",
            ],
            cli.StdoutLines);
        Assert.Equal(
            ["! Installs and values may miss clicks older than 30 days: the server finds them through single clicks, which Kyberware keeps for 30 days by default."],
            cli.StderrLines);
        Assert.Equal(
            ["GET /api/v1/analytics/export?from=2026-09-01T00:00:00Z&to=2026-10-01T00:00:00Z&report=breakdown&format=csv&dimension=country"],
            StatsFixtures.RequestLines(cli));
    }

    [Fact]
    public async Task A_dimension_without_daily_totals_warns_about_old_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);

        int exit = await cli.RunAsync(
            "stats", "export", "--dimension", "ab_bucket", "--from", "2026-09-01", "--to", "2026-09-30", "-o", Path.Combine(cli.ScratchPath, "ab.csv"));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! Clicks older than 30 days may be missing: the server ranks by A/B bucket only from single clicks, which Kyberware keeps for 30 days by default."],
            cli.StderrLines);
        Assert.EndsWith("&dimension=ab_bucket", StatsFixtures.RequestLines(cli)[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_older_server_that_refuses_the_dimension_is_named_and_not_the_dimension()
    {
        // 1.0.0-a3 does not know ab_bucket. It leaves the trace_id out, by which the CLI knows a Kyberware server, when the
        // request does not accept a problem document.
        using CliHarness cli = StatsFixtures.Harness();
        cli.ServerNamesItsApi = false;
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, StatsFixtures.ExportPath, request =>
        {
            string trace = request.Headers.Accept.ToString().Contains("application/problem+json", StringComparison.Ordinal)
                ? ",\"trace_id\":\"0HNR43J3PJ8PK\""
                : string.Empty;

            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"type":"https://kyberware.net/problems/validation-failed","status":400,"errors":{"dimension":["Supported dimensions: ab_variant."]}"""
                    + trace + "}",
                    Encoding.UTF8,
                    "application/problem+json"),
            };
        });

        int exit = await cli.RunAsync(
            "stats", "export", "--report", "breakdown", "--dimension", "ab-bucket", "-o", Path.Combine(cli.ScratchPath, "buckets.csv"));

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("✗ This server is too old for this CLI client.", cli.StderrLines);
        Assert.DoesNotContain("ab_variant", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_quality_report_is_counted_exactly_and_a_parquet_name_chooses_the_format()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, ParquetBody, ParquetType);
        string path = Path.Combine(cli.ScratchPath, "quality.PARQUET");

        int exit = await cli.RunAsync("stats", "export", "--report", "quality", "--last", "90d", "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ParquetBody, File.ReadAllBytes(path));
        Assert.Equal(
            ["GET /api/v1/analytics/export?from=2026-09-06T17:42:13Z&to=2026-12-05T17:42:13Z&report=attribution_quality&format=parquet"],
            StatsFixtures.RequestLines(cli));
        Assert.Equal(ParquetType + ", application/problem+json", cli.Requests[0].Headers["Accept"]);
        Assert.Equal(
            // Bratislava keeps summer time in September (UTC+2) and winter time in December (UTC+1).
            ["✓ Saved the attribution quality for 2026-09-06 19:42 to 2026-12-05 18:42 to " + path + " (" + StatsTestSupport.Size(ParquetBody) + ")."],
            cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task The_quality_report_of_the_platform_bot_gets_no_parameter_about_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);

        int exit = await cli.RunAsync(
            "stats", "export", "--report", "quality", "--platform", "bot", "-o", Path.Combine(cli.ScratchPath, "quality.csv"));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["GET /api/v1/analytics/export?" + StatsFixtures.DefaultWindow + "&platform=bot&report=attribution_quality&format=csv"],
            StatsFixtures.RequestLines(cli));
    }

    [Fact]
    public async Task The_query_carries_the_filters_then_the_report_and_its_own_parameters()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);

        int exit = await cli.RunAsync(
            "stats", "export", "--grain", "hour", "--last", "7d", "--country", "SK", "--platform", "ios", "--include-bots", "-o", Path.Combine(cli.ScratchPath, "h.csv"));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "GET /api/v1/analytics/export?from=2026-11-28T17:42:13Z&to=2026-12-05T17:42:13Z&country=SK&platform=ios&include_bots=true"
                    + "&report=timeseries&format=csv&grain=hour",
            ],
            StatsFixtures.RequestLines(cli));
        Assert.StartsWith("✓ Saved the time series by hour for " + StatsTestSupport.LastWeek + " to ", cli.StdoutLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_breakdown_sends_the_limit_it_was_given()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);

        int exit = await cli.RunAsync(
            "stats", "export", "--report", "Breakdown", "--dimension", "template", "--limit", "50", "--format", "csv", "-o", Path.Combine(cli.ScratchPath, "t.txt"));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["GET /api/v1/analytics/export?" + StatsFixtures.DefaultWindow + "&report=breakdown&format=csv&dimension=campaign&limit=50"],
            StatsFixtures.RequestLines(cli));
        Assert.StartsWith("✓ Saved the breakdown by template for ", cli.StdoutLines[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "--report", "daily" }, "\"daily\" is not a report. Use timeseries, breakdown or quality.")]
    [InlineData(
        new[] { "--dimension", "city" },
        "\"city\" is not a dimension. Use one of: country, region, platform, os-family, device-class, channel, language, referrer-host, decision, link, template, ab-bucket.")]
    [InlineData(new[] { "--report", "timeseries", "--dimension", "country" }, "--dimension works only with the breakdown report: leave it out, or use --report breakdown.")]
    [InlineData(new[] { "--report", "quality", "--dimension", "country" }, "--dimension works only with the breakdown report: leave it out, or use --report breakdown.")]
    [InlineData(new[] { "--report", "breakdown" }, "The breakdown report needs --dimension, for example --dimension channel.")]
    [InlineData(new[] { "--grain", "year" }, "\"year\" is not a grain. Use hour, day, week or month.")]
    [InlineData(new[] { "--dimension", "country", "--grain", "hour" }, "--grain works only with the timeseries report: leave it out, or use --report timeseries.")]
    [InlineData(new[] { "--report", "quality", "--grain", "day" }, "--grain works only with the timeseries report: leave it out, or use --report timeseries.")]
    [InlineData(new[] { "--dimension", "country", "--limit", "0" }, "--limit must be between 1 and 100000.")]
    [InlineData(new[] { "--dimension", "country", "--limit", "100001" }, "--limit must be between 1 and 100000.")]
    [InlineData(new[] { "--limit", "10" }, "--limit works only with the breakdown report: leave it out, or use --report breakdown.")]
    [InlineData(
        new[] { "--report", "quality", "--country", "SK" },
        "--country does not apply to the quality report: it counts installs, which carry no country. Leave --country out.")]
    [InlineData(
        new[] { "--report", "attribution-quality", "--include-bots" },
        "--include-bots does not apply to the quality report: it counts installs, and bots only click. Leave --include-bots out.")]
    [InlineData(new[] { "--format", "xlsx" }, "--format must be csv or parquet.")]
    [InlineData(new[] { "--format", "parquet", "-o", "report.csv" }, "The file name ends in .csv, but --format is parquet.")]
    [InlineData(new[] { "--format", "CSV", "-o", "report.Parquet" }, "The file name ends in .Parquet, but --format is csv.")]
    [InlineData(new[] { "-o", " " }, "Name the file with -o, or leave -o out to save the report under its default name.")]
    [InlineData(new[] { "-o", "-", "--json" }, "-o - writes the report to standard output, so it cannot be combined with --json or --output.")]
    [InlineData(new[] { "-o", "-", "--output", "yaml" }, "-o - writes the report to standard output, so it cannot be combined with --json or --output.")]
    public async Task Every_check_comes_before_the_profile_and_any_request(string[] options, string message)
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync(["stats", "export", .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + message], cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task Parquet_bytes_never_go_to_a_terminal()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.Interactive = true;
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, ParquetBody, ParquetType);

        int exit = await cli.RunAsync("stats", "export", "--format", "parquet", "-o", "-");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Parquet bytes would garble the terminal. Save them with -o <file>."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Parquet_bytes_go_to_a_redirected_standard_output_unchanged()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, ParquetBody, ParquetType);

        int exit = await cli.RunAsync("stats", "export", "--report", "quality", "--format", "parquet", "-o", "-");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ParquetBody, cli.StdoutBytes.ToArray());
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Csv_to_a_redirected_standard_output_is_the_servers_bytes_and_the_notices_go_to_standard_error()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        byte[] body = Encoding.UTF8.GetBytes("bucket,clicks,installs,conversions\r\n2026-09-07T00:00:00Z,5,1,0\r\nevil\u001B]0;title\r\n");
        cli.AnswerDownload(StatsFixtures.ExportPath, body, CsvType);

        int exit = await cli.RunAsync("stats", "export", "--last", "90d", "-o", "-");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, cli.StdoutBytes.ToArray());
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.Equal([UtcDaysInfo, EndsEarlyWarning], cli.StderrLines);
        Assert.Equal(
            ["GET /api/v1/analytics/export?from=2026-09-07T00:00:00Z&to=2026-12-05T00:00:00Z&report=timeseries&format=csv&grain=day"],
            StatsFixtures.RequestLines(cli));
    }

    [Fact]
    public async Task Csv_to_a_terminal_is_made_terminal_safe()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.Interactive = true;
        await cli.SeedSignedInAsync();
        byte[] body = Encoding.UTF8.GetBytes(
            "dimension,key,clicks,installs,value\r\ncountry,a\u001Bb\u0007c\rd\u0085e\tf,1,0,\r\ncountry,SK,2,0,\r\n");
        cli.AnswerDownload(StatsFixtures.ExportPath, body, CsvType);

        int exit = await cli.RunAsync("stats", "export", "--dimension", "country", "-o", "-");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "dimension,key,clicks,installs,value\r\ncountry,a\uFFFDb\uFFFDc\uFFFDd\uFFFDe\tf,1,0,\r\ncountry,SK,2,0,\r\n",
            Encoding.UTF8.GetString(cli.StdoutBytes.ToArray()));
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.DoesNotContain("Downloading", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_character_split_across_two_blocks_reaches_the_terminal_whole()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.Interactive = true;
        await cli.SeedSignedInAsync();
        StringBuilder text = new("bucket,clicks,installs,conversions\r\n");
        text.Append('x', 81_919 - text.Length);
        text.Append("\u20AC\r\n");
        byte[] body = Encoding.UTF8.GetBytes(text.ToString());
        Assert.Equal(0xE2, body[81_919]);
        cli.AnswerDownload(StatsFixtures.ExportPath, body, CsvType);

        int exit = await cli.RunAsync("stats", "export", "-o", "-");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, cli.StdoutBytes.ToArray());
    }

    [Fact]
    public async Task A_closed_standard_output_ends_with_exit_code_1()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        cli.StdoutBytesFailure = () => new IOException("Broken pipe");

        int exit = await cli.RunAsync("stats", "export", "-o", "-");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ Cannot write the report to standard output: Broken pipe.",
                "  Check that the program or file that receives the report is still there.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task An_existing_file_is_refused_before_the_request()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = cli.WriteFile("series.csv", "old");

        int exit = await cli.RunAsync("stats", "export", "-o", path);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + path + " already exists. Add --force to replace it."], cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.Equal("old", File.ReadAllText(path));
    }

    [Fact]
    public async Task Force_replaces_an_existing_file()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = cli.WriteFile("series.csv", "old");

        int exit = await cli.RunAsync("stats", "export", "-o", path, "--force");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(TimeSeriesBody, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(cli.ScratchPath, "*.tmp"));
    }

    [Fact]
    public async Task Progress_is_shown_on_standard_error_only_when_it_is_a_terminal()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.Interactive = true;
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("\rDownloading " + StatsTestSupport.Size(TimeSeriesBody), cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001B", cli.Stderr, StringComparison.Ordinal);
        Assert.StartsWith("✓ Saved the time series by day for ", cli.StdoutLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_media_type_writes_nothing()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, Encoding.UTF8.GetBytes("<html></html>"), "text/html");
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "-o", path);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            ["✗ The server did not answer with a CSV file.", "  Run the command again with --verbose to see the answer."],
            cli.StderrLines);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(cli.ScratchPath, "*.tmp"));
    }

    [Fact]
    public async Task A_parquet_export_answered_with_another_type_writes_nothing()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = Path.Combine(cli.ScratchPath, "series.parquet");

        int exit = await cli.RunAsync("stats", "export", "-o", path);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ The server did not answer with a Parquet file.", cli.StderrLines[0]);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_key_without_analytics_read_is_refused()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerStatus(StatsFixtures.ExportPath, HttpStatusCode.Forbidden);
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "-o", path);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([StatsTestSupport.ReadAnalyticsMessage, StatsTestSupport.WhoamiHint], cli.StderrLines);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_refused_report_shows_the_servers_detail()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            StatsFixtures.ExportPath,
            _ => StatsTestSupport.Invalid(
                "The requested report is not one this endpoint can export.",
                "report",
                "Supported reports: timeseries, breakdown, attribution_quality."));

        int exit = await cli.RunAsync("stats", "export", "-o", Path.Combine(cli.ScratchPath, "series.csv"));

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ The server rejected the request because some values are not valid.",
                "  The requested report is not one this endpoint can export.",
                "  report: Supported reports: timeseries, breakdown, attribution_quality.",
                "  Correct the listed values and run the command again.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_rate_limited_export_is_sent_again_after_the_wait()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Get,
            StatsFixtures.ExportPath,
            StatsTestSupport.RateLimited,
            () => CliHarness.DownloadResponse(TimeSeriesBody, CsvType));
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.Requests.Count);
        Assert.Equal(cli.Requests[0].Uri, cli.Requests[1].Uri);
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays);
        Assert.Equal(TimeSeriesBody, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Ctrl_c_while_the_body_stalls_leaves_no_file_and_an_existing_target_untouched()
    {
        using CliHarness cli = StatsFixtures.Harness();
        using CancellationTokenSource interrupt = new();
        await cli.SeedSignedInAsync();
        cli.Cancellation = interrupt;
        cli.OnBodyEnd = interrupt.Cancel;
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType, stallAfter: 10);
        string path = cli.WriteFile("series.csv", "old");

        int exit = await cli.RunAsync("stats", "export", "-o", path, "--force");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["✗ The command was cancelled."], cli.StderrLines);
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(cli.ScratchPath, "*.tmp"));
    }

    [Fact]
    public async Task An_export_of_an_old_period_that_reaches_today_ends_at_its_start_and_says_how_to_get_the_rest()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "--last", "90d", "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                UtcDaysInfo,
                "✓ Saved the time series by day for 2026-09-07 to 2026-12-04 UTC to " + path + " (" + StatsTestSupport.Size(TimeSeriesBody) + ").",
            ],
            cli.StdoutLines);
        Assert.Equal([EndsEarlyWarning], cli.StderrLines);
    }

    [Fact]
    public async Task The_json_result_names_what_was_saved()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "-o", path, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal("timeseries", (string?)document["report"]);
        Assert.Null(document["dimension"]);
        Assert.Equal("day", (string?)document["grain"]);
        Assert.Equal("csv", (string?)document["format"]);
        Assert.Equal(path, (string?)document["file"]);
        Assert.Equal(TimeSeriesBody.Length, (long)document["bytes"]!);
        Assert.Equal("2026-11-05T17:42:13+00:00", (string?)document["from"]);
        Assert.Equal("2026-12-05T17:42:13+00:00", (string?)document["to"]);
        Assert.Null(document["utc_days"]);
        Assert.Equal("""{"include_bots":false}""", document["filters"]!.ToJsonString());
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task The_json_result_of_a_breakdown_in_whole_days_names_the_dimension()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);

        int exit = await cli.RunAsync(
            "stats", "export", "--dimension", "os-family", "--from", "2026-09-01", "--to", "2026-09-30", "-o", Path.Combine(cli.ScratchPath, "os.csv"), "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal("breakdown", (string?)document["report"]);
        Assert.Equal("os_family", (string?)document["dimension"]);
        Assert.Null(document["grain"]);
        Assert.True((bool)document["utc_days"]!);
        Assert.Equal("2026-09-01T00:00:00+00:00", (string?)document["from"]);
        Assert.Equal(
            [
                UtcDaysInfo,
                "! Clicks older than 30 days may be missing: the server ranks by OS family only from single clicks, which Kyberware keeps for 30 days by default.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task The_csv_result_is_one_row()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);
        string path = Path.Combine(cli.ScratchPath, "series.csv");

        int exit = await cli.RunAsync("stats", "export", "-o", path, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "report,format,file,bytes,from,to",
                "timeseries,csv," + CsvWriter.FormatField(path) + "," + TimeSeriesBody.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ",2026-11-05T17:42:13.0000000+00:00,2026-12-05T17:42:13.0000000+00:00",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task The_yaml_result_names_the_report()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, TimeSeriesBody, CsvType);

        int exit = await cli.RunAsync("stats", "export", "-o", Path.Combine(cli.ScratchPath, "series.csv"), "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("report: timeseries", cli.StdoutLines);
        Assert.Contains("format: csv", cli.StdoutLines);
    }
}
