using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Commands.Stats;

public sealed class StatsBreakdownCommandTests
{
    private const string ThirdLinkId = "7319422148110589955";

    private const string DefaultCountries = "By country · " + "2026-11-05 18:42 to 2026-12-05 18:42 · bots excluded";

    private const string BelongToClicks =
        "· Installs and values belong to the clicks of this period: an install whose click came earlier is counted in that earlier period.";

    private const string UtcDaysInfo =
        "· Counted in whole UTC days: by default Kyberware keeps single clicks for 30 days, and older clicks count only where the server keeps daily totals for them.";

    private const string InstallsWarning =
        "! Installs and values may miss clicks older than 30 days: the server finds them through single clicks, which Kyberware keeps for 30 days by default.";

    private const string RawRegionWarning =
        "! Clicks older than 30 days may be missing: the server ranks by region only from single clicks, which Kyberware keeps for 30 days by default.";

    private const string TopTen = "! Showing the top 10 of 37 countries. Add a larger --limit, at most 5000, to see more.";

    private const string ConsentDimension =
        "· Every click counted as unknown: the clicks did not carry this value (for example no referrer, or an address the server cannot place), or they were recorded in consent mode off, which keeps no country, region, platform, device, language or referrer. `kyberware workspace show` shows the consent mode.";

    [Fact]
    public async Task A_breakdown_by_link_names_the_links_and_keeps_the_id_of_a_deleted_one()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown(
                "link",
                AnalyticsFixtures.RowObject(LinkFixtures.LinkId, 8412, 903, ("EUR", 1204.50m), (null, 3.00m)),
                AnalyticsFixtures.RowObject(LinkFixtures.OtherLinkId, 3120, 310, ("USD", 310.00m)),
                AnalyticsFixtures.RowObject(ThirdLinkId, 2210, 118)));
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        cli.Answer("/api/v1/links/" + LinkFixtures.OtherLinkId, HttpStatusCode.OK, LinkFixtures.Link("black-fri", LinkFixtures.OtherLinkId));

        int exit = await cli.RunAsync("stats", "breakdown", "link", "--last", "7d");

        Assert.Equal(ExitCodes.Success, exit);
        string[] table = StatsTestSupport.Table(
            [false, true, false, true, true],
            ["Link", "Clicks", "Share", "Installs", "Values"],
            ["go.example.com/autumn", "8,412", StatsTestSupport.Share(8412, 8412, 13742), "903", "1,204.50 EUR, 3.00"],
            ["go.example.com/black-fri", "3,120", StatsTestSupport.Share(3120, 8412, 13742), "310", "310.00 USD"],
            [ThirdLinkId, "2,210", StatsTestSupport.Share(2210, 8412, 13742), "118", "-"]);
        string[] expected =
        [
            StatsFixtures.HeadingLine,
            string.Empty,
            "By link · " + StatsTestSupport.LastWeek + " · bots excluded",
            .. table,
            "· 3 links · for scripts: --json",
            BelongToClicks,
        ];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Equal(
            [
                "GET /api/v1/tenants/me",
                "GET /api/v1/analytics/breakdown?from=2026-11-28T17:42:13Z&to=2026-12-05T17:42:13Z&dimension=link&limit=5000",
                "GET " + LinkFixtures.LinkPath,
                "GET /api/v1/links/" + LinkFixtures.OtherLinkId,
                "GET /api/v1/links/" + ThirdLinkId,
            ],
            StatsFixtures.RequestLines(cli));
        StatsFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData("country", "country")]
    [InlineData("os-family", "os_family")]
    [InlineData("OS_FAMILY", "os_family")]
    [InlineData("device-class", "device_class")]
    [InlineData("referrer_host", "referrer_host")]
    [InlineData("template", "campaign")]
    [InlineData("campaign", "campaign")]
    [InlineData("ab-bucket", "ab_bucket")]
    [InlineData("decision", "decision")]
    public async Task Every_dimension_name_and_alias_reaches_the_api_name(string typed, string apiName)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown(apiName));

        int exit = await cli.RunAsync("stats", "breakdown", typed, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["GET /api/v1/analytics/breakdown?" + StatsFixtures.DefaultWindow + "&dimension=" + apiName + "&limit=5000"],
            StatsFixtures.RequestLines(cli));
        Assert.Equal(apiName, (string?)JsonNode.Parse(cli.Stdout)!["dimension"]);
    }

    [Fact]
    public async Task Ten_rows_are_shown_by_default_and_the_cut_is_named()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country", StatsFixtures.Countries(37)));

        int exit = await cli.RunAsync("stats", "breakdown", "country");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(DefaultCountries, lines[2]);
        Assert.Equal(["Country", "Clicks", "Share", "Installs"], StatsTestSupport.Cells(lines[3]));
        long total = Enumerable.Range(0, 37).Sum(i => 1000L - i);
        Assert.Equal(
            StatsTestSupport.Table(
                [false, true, false, true],
                ["Country", "Clicks", "Share", "Installs"],
                ["AA", "1,000", StatsTestSupport.Share(1000, 1000, total), "100"],
                ["AB", "999", StatsTestSupport.Share(999, 1000, total), "99"])[1],
            lines[4]);
        Assert.Equal("AJ", StatsTestSupport.Cells(lines[13])[0]);
        Assert.Equal("· for scripts: --json", lines[14]);
        Assert.Equal(BelongToClicks, lines[15]);
        Assert.Equal(16, lines.Length);
        Assert.Equal([TopTen], cli.StderrLines);
    }

    [Fact]
    public async Task The_cut_is_named_in_the_machine_formats_too()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country", StatsFixtures.Countries(37)));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        long total = Enumerable.Range(0, 37).Sum(i => 1000L - i);
        Assert.Equal(37, (int)document["row_count"]!);
        Assert.True((bool)document["complete"]!);
        Assert.Equal(total, (long)document["clicks"]!);
        Assert.Equal(10, document["rows"]!.AsArray().Count);
        Assert.Equal("AA", (string?)document["rows"]![0]!["key"]);
        Assert.Equal(
            "\"share\": " + StatsFormatShare(1000, total),
            StatsTestSupport.Member(cli.Stdout, "share"));
        Assert.Null(document["utc_days"]);
        Assert.Equal("country", (string?)document["dimension"]);
        Assert.Equal([TopTen], cli.StderrLines);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_row_without_all_its_amounts_is_named_in_each_format()
    {
        const string Warning = "! Some rows do not have all their values: the server gives at most 200 currencies for one row, the real ones first.";
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        JsonObject cut = AnalyticsFixtures.RowObject("SK", 20, 2, ("EUR", 2.5000m));
        cut["values_truncated"] = true;
        StatsFixtures.AnswerJson(
            cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country", cut, AnalyticsFixtures.RowObject("CZ", 10, 1)));

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("stats", "breakdown", "country"));
        Assert.Contains(Warning, cli.StderrLines);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("stats", "breakdown", "country", "--json"));
        JsonArray rows = JsonNode.Parse(cli.Stdout)!["rows"]!.AsArray();
        Assert.True((bool)rows[0]!["values_truncated"]!);
        Assert.False(rows[1]!.AsObject().ContainsKey("values_truncated"));
        Assert.Contains(Warning, cli.StderrLines);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("stats", "breakdown", "country", "--output", "csv"));
        Assert.EndsWith(",EUR=2.5000,0.6667,true", cli.StdoutLines[1], StringComparison.Ordinal);
        Assert.EndsWith(",,0.3333,", cli.StdoutLines[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_json_and_yaml_rows_carry_one_amount_for_each_currency()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown(
                "country",
                AnalyticsFixtures.RowObject("SK", 20, 2, ("EUR", 120.5000m), (null, 3.0000m)),
                AnalyticsFixtures.RowObject("CZ", 10, 1)));

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("stats", "breakdown", "country", "--json"));
        JsonArray rows = JsonNode.Parse(cli.Stdout)!["rows"]!.AsArray();
        Assert.Equal("""[{"currency":"EUR","value":120.5000},{"value":3.0000}]""", rows[0]!["values"]!.ToJsonString());
        Assert.Equal("[]", rows[1]!["values"]!.ToJsonString());

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("stats", "breakdown", "country", "--output", "yaml"));
        Assert.Contains("- currency: EUR\n        value: 120.5000\n      - value: 3.0000\n", cli.Stdout.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("values: []", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_csv_rows_start_with_the_counted_period()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown(
                "country",
                AnalyticsFixtures.RowObject("SK", 20, 2, ("EUR", 2.5000m), (null, 1.0000m)),
                AnalyticsFixtures.RowObject("CZ", 10, 1)));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        const string Period = "2026-11-05T17:42:13.0000000+00:00,2026-12-05T17:42:13.0000000+00:00,";
        Assert.Equal(
            [
                "from,to,dimension,key,clicks,installs,values,share,values_truncated",
                Period + "country,SK,20,2,EUR=2.5000;unknown=1.0000,0.6667,",
                Period + "country,CZ,10,1,,0.3333,",
            ],
            cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task The_csv_cut_is_named_on_standard_error()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country", StatsFixtures.Countries(37)));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(11, cli.StdoutLines.Length);
        Assert.Equal([TopTen], cli.StderrLines);
    }

    [Fact]
    public async Task On_a_terminal_a_csv_key_with_a_control_character_is_shown_as_a_replacement()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.Interactive = true;
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("referrer_host", AnalyticsFixtures.RowObject("evil\u001B]0;title", 5, 0)));

        int exit = await cli.RunAsync("stats", "breakdown", "referrer-host", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(",referrer_host,evil\uFFFD]0;title,5,0,,1.0000", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001B", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_row_is_named_in_the_singular()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("channel", AnalyticsFixtures.RowObject("browser", 7, 0)));

        int exit = await cli.RunAsync("stats", "breakdown", "channel");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 1 channel · for scripts: --json", cli.StdoutLines[^1]);
        Assert.Equal(["Channel", "Clicks", "Share", "Installs"], StatsTestSupport.Cells(cli.StdoutLines[3]));
        Assert.Equal("browser", StatsTestSupport.Cells(cli.StdoutLines[4])[0]);
        Assert.DoesNotContain(BelongToClicks, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task A_limit_of_one_names_the_top_value_in_the_singular()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country", StatsFixtures.Countries(37)));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--limit", "1");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["! Showing the top country of 37 countries. Add a larger --limit, at most 5000, to see more."], cli.StderrLines);
        Assert.Equal("· for scripts: --json", cli.StdoutLines[5]);
    }

    [Fact]
    public async Task A_limit_of_5000_says_that_it_is_the_most_this_command_shows()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerByFrom(
            cli,
            StatsFixtures.BreakdownPath,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["2026-09-07T00:00:00Z"] = Page("a", 3000),
                ["2026-12-05T00:00:00Z"] = Page("b", 3000),
            });

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--last", "90d", "--limit", "5000", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [UtcDaysInfo, InstallsWarning, "! Showing the top 5,000 of 6,000 countries, the most this command shows."],
            cli.StderrLines);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(6000, (int)document["row_count"]!);
        Assert.Equal(5000, document["rows"]!.AsArray().Count);
        Assert.True((bool)document["utc_days"]!);
        Assert.Equal("2026-09-07T00:00:00+00:00", (string?)document["from"]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("5001")]
    public async Task A_limit_outside_1_to_5000_is_refused_before_any_request(string limit)
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--limit", limit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --limit must be between 1 and 5000."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("city", "✗ \"city\" is not a dimension. Use one of: country, region, platform, os-family, device-class, channel, language, referrer-host, decision, link, template, ab-bucket.")]
    [InlineData(" ", "✗ Name the dimension, for example channel.")]
    public async Task An_unknown_dimension_is_refused_before_any_request(string dimension, string message)
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync("stats", "breakdown", dimension, "--limit", "0");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_breakdown_without_the_dimension_is_a_usage_error()
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync("stats", "breakdown");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Rows_that_may_have_been_cut_are_named_with_the_returned_count()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, StatsFixtures.FullPage("country"));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! There may be more countries than the 5,000 the server returned; shares and totals cover those only.",
                "! Showing the top 10 of 5,000 countries. Add a larger --limit, at most 5000, to see more.",
            ],
            cli.StderrLines);
        Assert.False((bool)JsonNode.Parse(cli.Stdout)!["complete"]!);
    }

    [Fact]
    public async Task A_dimension_with_daily_totals_in_whole_utc_days_warns_about_installs()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country", AnalyticsFixtures.RowObject("SK", 5, 1)));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--from", "2026-09-01", "--to", "2026-09-30");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([InstallsWarning], cli.StderrLines);
        Assert.Equal("By country · 2026-09-01 to 2026-09-30 UTC · bots excluded", cli.StdoutLines[2]);
        Assert.Contains(UtcDaysInfo, cli.StdoutLines);
        Assert.Equal(
            "GET /api/v1/analytics/breakdown?from=2026-09-01T00:00:00Z&to=2026-10-01T00:00:00Z&dimension=country&limit=5000",
            StatsFixtures.RequestLines(cli)[1]);
    }

    [Fact]
    public async Task A_dimension_without_daily_totals_in_whole_utc_days_warns_about_old_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("region", AnalyticsFixtures.RowObject("Bratislava", 5, 1)));

        int exit = await cli.RunAsync("stats", "breakdown", "region", "--from", "2026-09-01", "--to", "2026-09-30");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([RawRegionWarning], cli.StderrLines);
    }

    [Fact]
    public async Task A_visitor_dimension_with_only_unknown_clicks_points_at_the_consent_mode()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country", AnalyticsFixtures.RowObject("unknown", 50, 4)));

        int exit = await cli.RunAsync("stats", "breakdown", "country");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(ConsentDimension, lines[^3]);
        Assert.Equal("· 1 country · for scripts: --json", lines[^2]);
        Assert.Equal(BelongToClicks, lines[^1]);
    }

    [Theory]
    [InlineData("country", true)]
    [InlineData("channel", false)]
    public async Task The_consent_note_needs_a_visitor_dimension_and_unknown_alone(string dimension, bool withKnownRow)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        JsonObject[] rows = withKnownRow
            ? [AnalyticsFixtures.RowObject("unknown", 50, 4), AnalyticsFixtures.RowObject("SK", 10, 1)]
            : [AnalyticsFixtures.RowObject("unknown", 50, 4)];
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown(dimension, rows));

        int exit = await cli.RunAsync("stats", "breakdown", dimension);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain(ConsentDimension, cli.StdoutLines);
    }

    [Fact]
    public async Task An_empty_breakdown_says_that_there_is_nothing_to_rank()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country"));

        int exit = await cli.RunAsync("stats", "breakdown", "country");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [StatsFixtures.HeadingLine, string.Empty, DefaultCountries, "· No clicks in this period, so there is nothing to rank."],
            cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task An_empty_breakdown_with_a_country_points_at_the_consent_mode()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("channel"));

        int exit = await cli.RunAsync("stats", "breakdown", "channel", "--country", "SK");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "· No clicks matched --country: clicks recorded in consent mode off carry no country or platform. `kyberware workspace show` shows the consent mode.",
            cli.StdoutLines[^1]);
        Assert.Equal("· No clicks in this period, so there is nothing to rank.", cli.StdoutLines[^2]);
    }

    [Fact]
    public async Task An_empty_breakdown_writes_an_empty_document_and_a_csv_header()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country"));

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("stats", "breakdown", "country", "--json"));
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Empty(document["rows"]!.AsArray());
        Assert.Equal(0, (int)document["row_count"]!);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("stats", "breakdown", "country", "--output", "csv"));
        Assert.Equal(["from,to,dimension,key,clicks,installs,values,share,values_truncated"], cli.StdoutLines);
    }

    [Fact]
    public async Task An_empty_breakdown_in_whole_utc_days_keeps_the_notes_that_explain_missing_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("region"));

        int exit = await cli.RunAsync("stats", "breakdown", "region", "--from", "2026-09-01", "--to", "2026-09-30");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                StatsFixtures.HeadingLine,
                string.Empty,
                "By region · 2026-09-01 to 2026-09-30 UTC · bots excluded",
                "· No clicks in this period, so there is nothing to rank.",
                UtcDaysInfo,
            ],
            cli.StdoutLines);
        Assert.Equal([RawRegionWarning], cli.StderrLines);
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--output=csv")]
    public async Task An_empty_breakdown_in_whole_utc_days_keeps_its_notes_on_standard_error_in_the_machine_formats(string format)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country"));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--from", "2026-09-01", "--to", "2026-09-30", format);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([UtcDaysInfo, InstallsWarning], cli.StderrLines);
        Assert.DoesNotContain("nothing to rank", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_old_breakdown_shorter_than_a_day_warns_that_its_single_clicks_may_be_gone()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("region"));

        int exit = await cli.RunAsync("stats", "breakdown", "region", "--from", "2026-10-01T09:00Z", "--to", "2026-10-01T11:00Z");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· No clicks in this period, so there is nothing to rank.", cli.StdoutLines[^1]);
        Assert.Equal(
            [
                "! This period started more than 30 days ago and is shorter than a day, so it is counted from single clicks,"
                    + " which Kyberware keeps for 30 days by default; older ones may be missing.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_breakdown_by_template_names_the_templates()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown(
                "campaign",
                AnalyticsFixtures.RowObject(LinkFixtures.TemplateId, 100, 10),
                AnalyticsFixtures.RowObject("unknown", 50, 5)));
        cli.Answer(StatsFixtures.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("stats", "breakdown", "template");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("By template · " + StatsFixtures.DefaultHeading, cli.StdoutLines[2]);
        Assert.Equal(["Template", "Clicks", "Share", "Installs"], StatsTestSupport.Cells(cli.StdoutLines[3]));
        Assert.Equal("Autumn", StatsTestSupport.Cells(cli.StdoutLines[4])[0]);
        Assert.Equal("no template", StatsTestSupport.Cells(cli.StdoutLines[5])[0]);
        Assert.Equal("GET " + StatsFixtures.TemplatesPath + "?limit=200", StatsFixtures.RequestLines(cli)[^1]);
    }

    [Fact]
    public async Task A_key_that_may_not_read_links_shows_link_ids_with_a_notice()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("link", AnalyticsFixtures.RowObject(LinkFixtures.LinkId, 10, 0)));
        cli.AnswerStatus(LinkFixtures.LinkPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("stats", "breakdown", "link");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(LinkFixtures.LinkId, StatsTestSupport.Cells(lines[4])[0]);
        Assert.Equal("· The rows show link ids, because this key may not read links.", lines[^2]);
        Assert.Equal("· 1 link · for scripts: --json", lines[^1]);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public async Task The_machine_formats_carry_the_keys_and_look_nothing_up(string format)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("link", AnalyticsFixtures.RowObject(LinkFixtures.LinkId, 10, 0)));
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());

        int exit = await cli.RunAsync("stats", "breakdown", "link", "--output", format);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.Requests);
        Assert.Contains(LinkFixtures.LinkId, cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(LinkFixtures.ShortLink, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_without_analytics_read_is_refused()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsTestSupport.Refuse(cli, StatsFixtures.BreakdownPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("stats", "breakdown", "country");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([StatsTestSupport.ReadAnalyticsMessage, StatsTestSupport.WhoamiHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_dimension_shows_the_servers_detail()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            StatsFixtures.BreakdownPath,
            _ => StatsTestSupport.Invalid("The requested breakdown dimension is not supported.", "dimension", "Supported dimensions: country."));

        int exit = await cli.RunAsync("stats", "breakdown", "country", "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ The server rejected the request because some values are not valid.",
                "  The requested breakdown dimension is not supported.",
                "  dimension: Supported dimensions: country.",
                "  Correct the listed values and run the command again.",
            ],
            cli.StderrLines);
    }

    private static string StatsFormatShare(long part, long total) =>
        StatsFormat.Share(part, total).ToString(CultureInfo.InvariantCulture);

    private static string Page(string prefix, int count) =>
        AnalyticsFixtures.Breakdown(
            "country",
            [.. Enumerable.Range(0, count).Select(i => AnalyticsFixtures.RowObject(prefix + i.ToString("D4", CultureInfo.InvariantCulture), 10000 - i, 0))]);
}
