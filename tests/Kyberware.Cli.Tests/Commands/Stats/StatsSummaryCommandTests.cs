using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Commands.Keys;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Commands.Stats;

public sealed class StatsSummaryCommandTests
{
    private const string ComparesWithDefault = "· Change compares with 2026-10-06 to 2026-11-04 UTC.";

    private const string QualityLine =
        "· Of 6,523 installs, 78.0% were matched with certainty, 14.0% estimated and 8.0% not matched. Details: `kyberware stats quality`";

    private const string ChannelsLine = "· All channels: `kyberware stats breakdown channel`";

    private const string UtcDaysInfo =
        "· Counted in whole UTC days: by default Kyberware keeps single clicks for 30 days, and older clicks count only where the server keeps daily totals for them.";

    private const string CountryWarning =
        "! With --country, clicks older than 30 days may be missing: the server finds a country only on single clicks, which Kyberware keeps for 30 days by default.";

    private const string PlatformWarning =
        "! With --platform, the server filters conversions only where it counts from daily totals, and there by the platform of the install that sent them; conversions it counts one by one are not filtered by platform.";

    private const string EmptyComparisonWarning =
        "! The comparison period counted no clicks: it started more than 30 days ago, and this server may keep no daily totals that far back.";

    private const string NothingCounted = "· Nothing was counted in this period. Try a longer one, for example --last 90d.";

    [Fact]
    public async Task In_the_classic_windows_console_the_charts_use_only_characters_of_its_font()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.Interactive = true;
        cli.Platform = OSPlatform.Windows;
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(StatsTestSupport.DaySparkline(1, ChartGlyphs.Basic), cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(StatsTestSupport.Share(14681, 17826, 52431, ChartGlyphs.Basic), cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotMatch("[▁▂▃▅▆▇▏▎▍▋▊▉]", cli.Stdout);
    }

    [Fact]
    public async Task In_windows_terminal_the_charts_keep_every_height()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.Interactive = true;
        cli.Platform = OSPlatform.Windows;
        cli.Variables[ChartGlyphs.WindowsTerminalVariable] = "0a1b2c3d";
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(StatsTestSupport.DaySparkline(1), cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(StatsTestSupport.Share(14681, 17826, 52431), cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_default_summary_is_the_example_of_the_spec()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        Dictionary<string, string> configBefore = KeyTestSupport.ConfigFiles(cli);

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        string[] table = StatsTestSupport.Table(
            [false, true, false, false],
            ["", "Total", "Per day", "Change"],
            ["Clicks", "52,431", StatsTestSupport.DaySparkline(1), "▲ 12.4%"],
            ["Installs", "6,523", StatsTestSupport.DaySparkline(10), "▲ 4.1%"],
            ["Conversions", "812", StatsTestSupport.DaySparkline(100), "▼ 3.0%"],
            ["Conversion rate", "1.6%", string.Empty, "▼ 0.2 points"]);
        string[] channels = StatsTestSupport.Table(
            [false, true, false],
            ["Channel", "Clicks", "Share"],
            ["Instagram in-app", "17,826", StatsTestSupport.Share(17826, 17826, 52431)],
            ["browser", "14,681", StatsTestSupport.Share(14681, 17826, 52431)],
            ["Facebook in-app", "7,340", StatsTestSupport.Share(7340, 17826, 52431)],
            ["WhatsApp in-app", "4,719", StatsTestSupport.Share(4719, 17826, 52431)],
            ["other (3 channels)", "7,865", StatsTestSupport.Share(7865, 17826, 52431)]);
        string[] expected =
        [
            StatsFixtures.HeadingLine,
            string.Empty,
            StatsFixtures.DefaultHeading,
            .. table,
            ComparesWithDefault,
            QualityLine + ".",
            string.Empty,
            "By channel",
            .. channels,
            ChannelsLine + ".",
        ];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Equal(
            [
                "GET /api/v1/tenants/me",
                "GET /api/v1/analytics/timeseries?" + StatsFixtures.DefaultWindow + "&grain=day",
                "GET /api/v1/analytics/funnels?" + StatsFixtures.DefaultPreviousWindow,
                "GET /api/v1/analytics/attribution-quality?" + StatsFixtures.DefaultWindow,
                "GET /api/v1/analytics/breakdown?" + StatsFixtures.DefaultWindow + "&dimension=channel&limit=5000",
            ],
            StatsFixtures.RequestLines(cli));
        StatsFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        Assert.Equal(configBefore, KeyTestSupport.ConfigFiles(cli));
    }

    [Fact]
    public async Task The_example_bars_are_those_of_the_design()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        _ = await cli.RunAsync("stats", "summary");

        string[] lines = cli.StdoutLines;
        int channels = Array.IndexOf(lines, "By channel");
        // The label column is as wide as "other (3 channels)", 18 characters, and two spaces part the columns.
        Assert.Equal("Instagram in-app" + new string(' ', 4) + "17,826  " + new string('█', 20) + "  34.0%", lines[channels + 2]);
        Assert.Equal("browser" + new string(' ', 13) + "14,681  " + new string('█', 16) + "▌" + new string(' ', 5) + "28.0%", lines[channels + 3]);
    }

    [Fact]
    public async Task A_workspace_the_key_may_not_read_leaves_the_rest_unchanged()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.Forbid(cli, StatsFixtures.TenantPath);

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "Kyberware CLI " + CliApplication.ProductVersion + "  · go.example.test · workspace not visible to this key",
            cli.StdoutLines[0]);
        Assert.Equal(StatsFixtures.DefaultHeading, cli.StdoutLines[2]);
        Assert.Contains(ComparesWithDefault, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Equal(5, cli.Requests.Count);
    }

    [Fact]
    public async Task The_json_document_carries_the_counted_periods_every_bucket_and_every_channel()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal("2026-11-05T17:42:13+00:00", (string?)document["from"]);
        Assert.Equal("2026-12-05T17:42:13+00:00", (string?)document["to"]);
        Assert.Null(document["utc_days"]);
        Assert.Equal("day", (string?)document["grain"]);
        Assert.Equal("""{"include_bots":false}""", document["filters"]!.ToJsonString());
        Assert.Equal(52431, (long)document["totals"]!["clicks"]!);
        Assert.Equal(5102, (long)document["totals"]!["attributed"]!);
        Assert.Equal(31, document["points"]!.AsArray().Count);
        Assert.Equal("2026-11-05T00:00:00+00:00", (string?)document["points"]![0]!["bucket"]);
        Assert.Equal("2026-10-06T00:00:00+00:00", (string?)document["previous"]!["from"]);
        Assert.Equal("2026-11-05T00:00:00+00:00", (string?)document["previous"]!["to"]);
        Assert.True((bool)document["previous"]!["utc_days"]!);
        Assert.Equal(46651, (long)document["previous"]!["totals"]!["clicks"]!);
        Assert.Equal(5088, (long)document["quality"]!["deterministic"]!);
        Assert.Equal(6, document["quality"]!["by_match_type"]!.AsArray().Count);
        JsonArray channels = document["channels"]!.AsArray();
        Assert.Equal(7, channels.Count);
        Assert.Equal("in_app_ig", (string?)channels[0]!["key"]);
        Assert.Empty(channels[1]!["values"]!.AsArray());
        Assert.Equal("\"share\": 0.3400", StatsTestSupport.Member(cli.Stdout, "share"));
        Assert.Equal("\"conversion_rate\": 0.0155", StatsTestSupport.Member(cli.Stdout, "conversion_rate"));
        Assert.Equal("""[{"currency":"EUR","value":1204.5000},{"value":3.0000}]""", channels[0]!["values"]!.ToJsonString());
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == StatsFixtures.TenantPath);
        Assert.Equal(4, cli.Requests.Count);
    }

    [Fact]
    public async Task The_yaml_document_has_the_same_members()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("grain: day", cli.StdoutLines);
        Assert.DoesNotContain(cli.StdoutLines, line => line.StartsWith("utc_days", StringComparison.Ordinal));
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("previous:", StringComparison.Ordinal));
        Assert.Contains(cli.StdoutLines, line => line.StartsWith("channels:", StringComparison.Ordinal));
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == StatsFixtures.TenantPath);
    }

    [Fact]
    public async Task The_csv_has_one_row_per_metric_with_both_periods_on_every_row()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        const string Periods = "2026-11-05T17:42:13.0000000+00:00,2026-12-05T17:42:13.0000000+00:00,"
            + "2026-10-06T00:00:00.0000000+00:00,2026-11-05T00:00:00.0000000+00:00,";
        Assert.Equal(
            [
                "from,to,previous_from,previous_to,metric,total,previous",
                Periods + "clicks,52431,46651",
                Periods + "installs,6523,6266",
                Periods + "attributed,5102,4980",
                Periods + "conversions,812,837",
                Periods + "conversion_rate,0.0155,0.0179",
            ],
            cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Equal(4, cli.Requests.Count);
    }

    [Fact]
    public async Task The_last_seven_days_compare_with_the_seven_days_right_before()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--last", "7d");

        Assert.Equal(ExitCodes.Success, exit);
        string[] requests = StatsFixtures.RequestLines(cli);
        Assert.Equal("GET /api/v1/analytics/timeseries?from=2026-11-28T17:42:13Z&to=2026-12-05T17:42:13Z&grain=day", requests[1]);
        Assert.Equal("GET /api/v1/analytics/funnels?from=2026-11-21T17:42:13Z&to=2026-11-28T17:42:13Z", requests[2]);
        Assert.Equal(StatsTestSupport.LastWeek + " · bots excluded", cli.StdoutLines[2]);
        Assert.Contains("· Change compares with 2026-11-21 18:42 to 2026-11-28 18:42.", cli.StdoutLines);
        Assert.Contains(QualityLine + " with the same options.", cli.StdoutLines);
        Assert.Contains(ChannelsLine + " with the same options.", cli.StdoutLines);
        Assert.DoesNotContain(UtcDaysInfo, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task The_last_90_days_are_counted_in_two_parts_and_compared_with_the_whole_days_before_them()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerByFrom(
            cli,
            StatsFixtures.TimeSeriesPath,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["2026-09-07T00:00:00Z"] = StatsTestSupport.OneBucket(AnalyticsFixtures.FunnelObject(40000, 4000, 3000, 400, 0.0100m)),
                ["2026-12-05T00:00:00Z"] = StatsTestSupport.OneBucket(AnalyticsFixtures.FunnelObject(1000, 100, 80, 10, 0.0100m)),
            });
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, StatsFixtures.ExamplePrevious());
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("channel", StatsFixtures.ExampleChannels()));

        int exit = await cli.RunAsync("stats", "summary", "--last", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "GET /api/v1/tenants/me",
                "GET /api/v1/analytics/timeseries?from=2026-09-07T00:00:00Z&to=2026-12-05T00:00:00Z&grain=week",
                "GET /api/v1/analytics/timeseries?from=2026-12-05T00:00:00Z&to=2026-12-05T17:42:13Z&grain=week",
                "GET /api/v1/analytics/funnels?from=2026-06-09T00:00:00Z&to=2026-09-07T00:00:00Z",
                "GET /api/v1/analytics/attribution-quality?from=2026-09-07T00:00:00Z&to=2026-12-05T17:42:13Z",
                "GET /api/v1/analytics/breakdown?from=2026-09-07T00:00:00Z&to=2026-12-05T00:00:00Z&dimension=channel&limit=5000",
                "GET /api/v1/analytics/breakdown?from=2026-12-05T00:00:00Z&to=2026-12-05T17:42:13Z&dimension=channel&limit=5000",
            ],
            StatsFixtures.RequestLines(cli));
        string[] lines = cli.StdoutLines;
        Assert.Equal("2026-09-07 00:00 UTC to 2026-12-05 18:42 · bots excluded", lines[2]);
        string[] clicks = StatsTestSupport.Cells(Assert.Single(lines, line => line.StartsWith("Clicks ", StringComparison.Ordinal)));
        Assert.Equal("41,000", clicks[1]);
        Assert.Equal("▼ 12.1%", clicks[^1]);
        Assert.Contains(UtcDaysInfo, lines);
        Assert.Contains("· Change compares with 2026-06-09 to 2026-09-06 UTC.", lines);
        Assert.True(Array.IndexOf(lines, UtcDaysInfo) < Array.IndexOf(lines, "· Change compares with 2026-06-09 to 2026-09-06 UTC."));
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Local_dates_older_than_30_days_are_counted_in_whole_utc_days()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--from", "2026-09-01", "--to", "2026-09-30");

        Assert.Equal(ExitCodes.Success, exit);
        string[] requests = StatsFixtures.RequestLines(cli);
        Assert.Equal("GET /api/v1/analytics/timeseries?from=2026-09-01T00:00:00Z&to=2026-10-01T00:00:00Z&grain=day", requests[1]);
        Assert.Equal("GET /api/v1/analytics/funnels?from=2026-08-02T00:00:00Z&to=2026-09-01T00:00:00Z", requests[2]);
        Assert.Equal("2026-09-01 to 2026-09-30 UTC · bots excluded", cli.StdoutLines[2]);
        Assert.Contains(UtcDaysInfo, cli.StdoutLines);
        Assert.Contains("· Change compares with 2026-08-02 to 2026-08-31 UTC.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_country_with_a_comparison_period_in_whole_days_warns_about_old_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--country", "sk");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("2026-11-05 18:42 to 2026-12-05 18:42 · country SK (clicks only) · bots excluded", cli.StdoutLines[2]);
        Assert.Equal([CountryWarning], cli.StderrLines);
        CapturedRequest quality = Assert.Single(cli.RequestsTo(HttpMethod.Get, StatsFixtures.QualityPath));
        Assert.DoesNotContain("country", quality.Uri.Query, StringComparison.Ordinal);
        Assert.All(
            cli.Requests.Skip(1).Where(request => request != quality),
            request => Assert.Contains("&country=SK", request.Uri.Query, StringComparison.Ordinal));
        Assert.Contains(QualityLine + ".", cli.StdoutLines);
        Assert.Contains(ChannelsLine + " with the same options.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_platform_with_a_comparison_period_in_whole_days_warns_about_conversions()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--platform", "iOS");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("2026-11-05 18:42 to 2026-12-05 18:42 · platform ios (not conversions) · bots excluded", cli.StdoutLines[2]);
        Assert.Equal([PlatformWarning], cli.StderrLines);
        Assert.Contains(QualityLine + " with the same options.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_platform_over_90_days_says_until_when_the_daily_totals_filter_conversions()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--last", "90d", "--platform", "ios");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "2026-09-07 00:00 UTC to 2026-12-05 18:42 · platform ios (conversions: only before 2026-12-05 UTC) · bots excluded",
            cli.StdoutLines[2]);
        Assert.Equal([PlatformWarning], cli.StderrLines);
    }

    [Fact]
    public async Task A_comparison_period_in_whole_days_without_clicks_is_named()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(0, 0, 0, 0, 0.0000m));

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([EmptyComparisonWarning], cli.StderrLines);
        string[] clicks = StatsTestSupport.Cells(Assert.Single(cli.StdoutLines, line => line.StartsWith("Clicks ", StringComparison.Ordinal)));
        Assert.Equal("new", clicks[^1]);
        string[] rate = StatsTestSupport.Cells(Assert.Single(cli.StdoutLines, line => line.StartsWith("Conversion rate ", StringComparison.Ordinal)));
        Assert.Equal("new", rate[^1]);
    }

    [Fact]
    public async Task An_empty_comparison_period_is_not_named_when_the_period_is_empty_too()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(cli, StatsFixtures.TimeSeriesPath, StatsTestSupport.EmptySeries());
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(0, 0, 0, 0, 0.0000m));

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Contains(NothingCounted, cli.StdoutLines);
    }

    [Fact]
    public async Task An_exact_comparison_period_without_clicks_is_not_named()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(0, 0, 0, 0, 0.0000m));

        int exit = await cli.RunAsync("stats", "summary", "--last", "7d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task A_country_that_matched_no_click_points_at_the_consent_mode()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(cli, StatsFixtures.TimeSeriesPath, StatsTestSupport.EmptySeries());

        int exit = await cli.RunAsync("stats", "summary", "--country", "SK");

        Assert.Equal(ExitCodes.Success, exit);
        string consent =
            "· No clicks matched --country: clicks recorded in consent mode off carry no country or platform. `kyberware workspace show` shows the consent mode.";
        string[] lines = cli.StdoutLines;
        Assert.Contains(consent, lines);
        Assert.True(Array.IndexOf(lines, consent) < Array.IndexOf(lines, ComparesWithDefault));
        Assert.Contains(NothingCounted, lines);
        Assert.Equal([CountryWarning], cli.StderrLines);
    }

    [Fact]
    public async Task A_period_that_ends_in_the_future_is_not_complete_yet()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--to", "2026-12-31");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("· The period ends in the future, so its numbers are not complete yet.", cli.StdoutLines);
        Assert.Equal("2026-12-02 to 2026-12-31 · bots excluded", cli.StdoutLines[2]);
    }

    [Fact]
    public async Task A_period_without_anything_counted_suggests_a_longer_one_and_has_no_quality_line_or_channels()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.TimeSeriesPath, StatsTestSupport.EmptySeries());
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, StatsFixtures.ExamplePrevious());
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.EmptyQuality());
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("channel"));

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(NothingCounted, lines[^1]);
        Assert.DoesNotContain(lines, line => line.StartsWith("· Of ", StringComparison.Ordinal));
        Assert.DoesNotContain("By channel", lines);
        Assert.DoesNotContain(lines, line => line.StartsWith("· All channels", StringComparison.Ordinal));
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task No_installs_leave_out_the_quality_line()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.EmptyQuality());

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain(cli.StdoutLines, line => line.StartsWith("· Of ", StringComparison.Ordinal));
        Assert.Contains("By channel", cli.StdoutLines);
    }

    [Fact]
    public async Task Up_to_five_channels_are_shown_each_on_its_own_row()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown(
                "channel",
                AnalyticsFixtures.RowObject("browser", 30000, 3000),
                AnalyticsFixtures.RowObject("in_app_ig", 20000, 2000),
                AnalyticsFixtures.RowObject("unknown", 2431, 100)));

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        int heading = Array.IndexOf(lines, "By channel");
        string[] expected = StatsTestSupport.Table(
            [false, true, false],
            ["Channel", "Clicks", "Share"],
            ["browser", "30,000", StatsTestSupport.Share(30000, 30000, 52431)],
            ["Instagram in-app", "20,000", StatsTestSupport.Share(20000, 30000, 52431)],
            ["unknown channel", "2,431", StatsTestSupport.Share(2431, 30000, 52431)]);
        Assert.Equal(expected, lines[(heading + 1)..(heading + 5)]);
        Assert.Equal(ChannelsLine + ".", lines[heading + 5]);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Channel_rows_that_add_up_to_less_than_the_clicks_may_have_been_cut()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown(
                "channel",
                AnalyticsFixtures.RowObject("browser", 1000, 0),
                AnalyticsFixtures.RowObject("in_app_ig", 1000, 0),
                AnalyticsFixtures.RowObject("in_app_fb", 1000, 0)));

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["! There may be more channels than the 3 the server returned; shares and totals cover those only."], cli.StderrLines);
        Assert.Contains("By channel", cli.StdoutLines);
    }

    [Fact]
    public async Task Without_channel_rows_there_is_no_channel_section()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("channel"));

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(QualityLine + ".", cli.StdoutLines[^1]);
        Assert.DoesNotContain("By channel", cli.StdoutLines);
    }

    [Fact]
    public async Task The_pointers_repeat_the_options_the_pointed_to_command_accepts()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--last", "7d", "--country", "SK", "--include-bots");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(QualityLine + " with the same options except --country and --include-bots.", cli.StdoutLines);
        Assert.Contains(ChannelsLine + " with the same options.", cli.StdoutLines);
        Assert.Equal(StatsTestSupport.LastWeek + " · country SK (clicks only) · bots included", cli.StdoutLines[2]);
    }

    [Theory]
    [InlineData("--country", " except --country")]
    [InlineData("--include-bots", " except --include-bots")]
    public async Task The_quality_pointer_names_the_option_it_leaves_out(string option, string except)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        string[] args = option == "--country"
            ? ["stats", "summary", "--link", LinkFixtures.LinkId, option, "SK"]
            : ["stats", "summary", "--link", LinkFixtures.LinkId, option];
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());

        int exit = await cli.RunAsync(args);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(QualityLine + " with the same options" + except + ".", cli.StdoutLines);
    }

    [Fact]
    public async Task A_link_narrows_every_read_and_says_what_it_does_to_installs()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());

        int exit = await cli.RunAsync("stats", "summary", "--link", LinkFixtures.LinkId);

        Assert.Equal(ExitCodes.Success, exit);
        string[] requests = StatsFixtures.RequestLines(cli);
        Assert.Equal("GET " + LinkFixtures.LinkPath, requests[0]);
        Assert.Equal("GET /api/v1/tenants/me", requests[1]);
        Assert.All(requests.Skip(2), line => Assert.Contains("&link_id=" + LinkFixtures.LinkId, line, StringComparison.Ordinal));
        Assert.Equal(StatsFixtures.DefaultHeading.Replace(" · bots", " · link go.example.com/autumn · bots", StringComparison.Ordinal), cli.StdoutLines[2]);
        Assert.Contains("· With --link, installs count only the installs attributed to that link.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_template_narrows_every_read_and_says_what_it_does_to_installs()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        cli.Answer(StatsFixtures.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("stats", "summary", "--template", "Autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(cli.Requests, request => request.Uri.Query.Contains("campaign_id=" + LinkFixtures.TemplateId, StringComparison.Ordinal));
        Assert.Contains("· With --template, installs count only the installs attributed to links of that template.", cli.StdoutLines);
        Assert.Equal(StatsFixtures.DefaultHeading.Replace(" · bots", " · template Autumn · bots", StringComparison.Ordinal), cli.StdoutLines[2]);
    }

    [Fact]
    public async Task An_hourly_curve_over_30_days_draws_the_newest_36_hours()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.TimeSeriesPath,
            StatsFixtures.FlatSeries("hour", new DateTimeOffset(2026, 11, 5, 17, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(1), 721, StatsFixtures.ExampleTotals()));

        int exit = await cli.RunAsync("stats", "summary", "--grain", "HOUR");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("GET /api/v1/analytics/timeseries?" + StatsFixtures.DefaultWindow + "&grain=hour", StatsFixtures.RequestLines(cli)[1]);
        Assert.Equal(["Total", "Last 36 hours", "Change"], StatsTestSupport.Cells(cli.StdoutLines[3]));
        string[] clicks = StatsTestSupport.Cells(cli.StdoutLines[4]);
        Assert.Equal(new string('▄', 36), clicks[2]);
    }

    [Fact]
    public async Task The_json_document_of_a_period_in_whole_days_says_so()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);

        int exit = await cli.RunAsync("stats", "summary", "--last", "90d", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.True((bool)document["utc_days"]!);
        Assert.Equal("2026-09-07T00:00:00+00:00", (string?)document["from"]);
        Assert.Equal("week", (string?)document["grain"]);
        Assert.True((bool)document["previous"]!["utc_days"]!);
        Assert.Equal([UtcDaysInfo], cli.StderrLines);
    }

    [Fact]
    public async Task The_machine_formats_write_the_warnings_to_standard_error_and_no_information_line()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());

        int exit = await cli.RunAsync("stats", "summary", "--country", "SK", "--link", LinkFixtures.LinkId, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CountryWarning], cli.StderrLines);
        Assert.Equal("SK", (string?)JsonNode.Parse(cli.Stdout)!["filters"]!["country"]);
        Assert.Equal(LinkFixtures.LinkId, (string?)JsonNode.Parse(cli.Stdout)!["filters"]!["link_id"]);
        Assert.DoesNotContain("·", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_without_analytics_read_is_refused_after_the_heading_read()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsTestSupport.Refuse(cli, StatsFixtures.TimeSeriesPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([StatsTestSupport.ReadAnalyticsMessage, StatsTestSupport.WhoamiHint], cli.StderrLines);
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.Equal(2, cli.Requests.Count);
    }

    [Fact]
    public async Task The_verbose_line_of_a_refusal_names_the_request()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsTestSupport.Refuse(cli, StatsFixtures.TimeSeriesPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("stats", "summary", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains(
            cli.StderrLines,
            line => line.StartsWith("  The server answered GET " + StatsFixtures.TimeSeriesPath + " with HTTP 403", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ExitCodes.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ExitCodes.ServerError)]
    public async Task Other_failures_are_translated(HttpStatusCode status, int code)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        StatsTestSupport.Refuse(cli, StatsFixtures.FunnelsPath, status);

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(code, exit);
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.StartsWith("✗ ", cli.StderrLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_ends_with_exit_code_1()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerExampleSummary(cli);
        cli.AnswerWith(HttpMethod.Get, StatsFixtures.TimeSeriesPath, _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("stats", "summary");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Theory]
    [InlineData("--grain", "year", "✗ \"year\" is not a grain. Use hour, day, week or month.")]
    [InlineData("--last", "800d", null)]
    [InlineData("--country", "Slovakia", "✗ \"Slovakia\" is not a country code. Use an ISO code such as SK.")]
    [InlineData("--platform", "linux", "✗ \"linux\" is not a platform. Use ios, android, desktop, other, bot or unknown.")]
    public async Task Usage_errors_come_before_the_profile_and_any_request(string option, string value, string? message)
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync("stats", "summary", option, value);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
        if (message is not null)
        {
            Assert.Equal(message, cli.StderrLines[0]);
        }
    }

    [Fact]
    public async Task The_window_is_checked_before_the_grain()
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync("stats", "summary", "--last", "7d", "--from", "2026-11-01", "--grain", "year");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Use either --last or --from, not both.", cli.StderrLines[0]);
    }
}
