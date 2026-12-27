using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Commands.Stats;

public sealed class StatsFunnelCommandTests
{
    private const string FunnelInstalls =
        "· Installs are first opens of your app in the period, with or without a click; attributed installs were matched to a click.";

    [Fact]
    public async Task The_funnel_is_the_example_of_the_spec()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(21840, 3102, 2511, 812, 0.0372m));

        int exit = await cli.RunAsync("stats", "funnel", "--platform", "ios");

        Assert.Equal(ExitCodes.Success, exit);
        string[] table = StatsTestSupport.Table(
            [false, true, false],
            ["Step", "Count", "Rate"],
            ["Clicks", "21,840", new string('█', 20)],
            ["Installs", "3,102", Padded(3102, 21840) + "  14.2% of clicks"],
            ["Attributed", "2,511", Padded(2511, 21840) + "  80.9% of installs"],
            ["Conversions", "812", Padded(812, 21840) + "   3.7% of clicks"]);
        string[] expected =
        [
            StatsFixtures.HeadingLine,
            string.Empty,
            "2026-11-05 18:42 to 2026-12-05 18:42 · platform ios · bots excluded",
            .. table,
            FunnelInstalls,
        ];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Equal(
            ["GET /api/v1/tenants/me", "GET /api/v1/analytics/funnels?" + StatsFixtures.DefaultWindow + "&platform=ios"],
            StatsFixtures.RequestLines(cli));
        StatsFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task Without_clicks_the_rates_of_clicks_are_left_out()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(0, 5, 3, 1, 0.0000m));

        int exit = await cli.RunAsync("stats", "funnel");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(["Clicks", "0"], StatsTestSupport.Cells(lines[4]));
        Assert.Equal(["Installs", "5", new string('█', 20)], StatsTestSupport.Cells(lines[5]));
        Assert.Equal(["Attributed", "3", Bar(3, 5), "60.0% of installs"], StatsTestSupport.Cells(lines[6]));
        Assert.Equal(["Conversions", "1", Bar(1, 5)], StatsTestSupport.Cells(lines[7]));
        Assert.Equal(FunnelInstalls, lines[^1]);
    }

    [Fact]
    public async Task Without_installs_the_rate_of_installs_is_left_out()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(100, 0, 0, 2, 0.0200m));

        int exit = await cli.RunAsync("stats", "funnel");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(["Installs", "0", "0.0% of clicks"], StatsTestSupport.Cells(lines[5]));
        Assert.Equal(["Attributed", "0"], StatsTestSupport.Cells(lines[6]));
        Assert.Equal(["Conversions", "2", Bar(2, 100), "2.0% of clicks"], StatsTestSupport.Cells(lines[7]));
    }

    [Fact]
    public async Task Nothing_counted_suggests_a_longer_period()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(0, 0, 0, 0, 0.0000m));

        int exit = await cli.RunAsync("stats", "funnel");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["Clicks", "0"], StatsTestSupport.Cells(cli.StdoutLines[4]));
        Assert.Equal(FunnelInstalls, cli.StdoutLines[^2]);
        Assert.Equal("· Nothing was counted in this period. Try a longer one, for example --last 90d.", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_link_and_a_template_say_what_they_do_to_installs_and_conversions()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(100, 10, 10, 1, 0.0100m));
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        cli.Answer(StatsFixtures.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("stats", "funnel", "--link", LinkFixtures.LinkId, "--template", "Autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                FunnelInstalls,
                "· With --link, only the installs attributed to that link count, and only the conversions they sent after the click.",
                "· With --template, only the installs attributed to links of that template count, and only the conversions they sent after the click.",
            ],
            cli.StdoutLines[^3..]);
        Assert.Equal(
            "2026-11-05 18:42 to 2026-12-05 18:42 · link go.example.com/autumn · template Autumn · bots excluded",
            cli.StdoutLines[2]);
        Assert.Equal(
            "GET /api/v1/analytics/funnels?" + StatsFixtures.DefaultWindow + "&link_id=" + LinkFixtures.LinkId + "&campaign_id=" + LinkFixtures.TemplateId,
            StatsFixtures.RequestLines(cli)[^1]);
    }

    [Fact]
    public async Task An_old_period_is_counted_in_whole_utc_days_in_two_parts_and_says_so()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerByFrom(
            cli,
            StatsFixtures.FunnelsPath,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["2026-09-07T00:00:00Z"] = AnalyticsFixtures.Funnel(9000, 900, 800, 90, 0.0100m),
                ["2026-12-05T00:00:00Z"] = AnalyticsFixtures.Funnel(1000, 100, 90, 10, 0.0100m),
            });

        int exit = await cli.RunAsync("stats", "funnel", "--last", "90d", "--platform", "ios");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "GET /api/v1/tenants/me",
                "GET /api/v1/analytics/funnels?from=2026-09-07T00:00:00Z&to=2026-12-05T00:00:00Z&platform=ios",
                "GET /api/v1/analytics/funnels?from=2026-12-05T00:00:00Z&to=2026-12-05T17:42:13Z&platform=ios",
            ],
            StatsFixtures.RequestLines(cli));
        string[] lines = cli.StdoutLines;
        Assert.Equal(
            "2026-09-07 00:00 UTC to 2026-12-05 18:42 · platform ios · bots excluded",
            lines[2]);
        Assert.Equal(["Clicks", "10,000", new string('█', 20)], StatsTestSupport.Cells(lines[4]));
        Assert.Equal(["Conversions", "100", Bar(100, 10000), "1.0% of clicks"], StatsTestSupport.Cells(lines[7]));
        Assert.Equal(
            "· Counted in whole UTC days: by default Kyberware keeps single clicks for 30 days, and older clicks count only where the server keeps daily totals for them.",
            lines[8]);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Theory]
    [InlineData("--link", LinkFixtures.LinkId)]
    [InlineData("--template", "Autumn")]
    public async Task A_link_or_a_template_over_an_old_period_warns_about_old_conversions(string option, string value)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(100, 10, 10, 1, 0.0100m));
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        cli.Answer(StatsFixtures.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("stats", "funnel", "--from", "2026-09-01", "--to", "2026-09-30", option, value, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(
            "! With --link and --template, conversions older than 30 days may be missing: the server finds the link of a conversion only on single events, which Kyberware keeps for 30 days by default.",
            cli.StderrLines);
    }

    [Fact]
    public async Task A_country_over_an_old_period_warns_about_old_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(100, 10, 10, 1, 0.0100m));

        int exit = await cli.RunAsync("stats", "funnel", "--from", "2026-09-01", "--to", "2026-09-30", "--country", "SK", "--platform", "ios");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! With --country, clicks older than 30 days may be missing: the server finds a country only on single clicks, which Kyberware keeps for 30 days by default."],
            cli.StderrLines);
        Assert.Equal(
            "2026-09-01 to 2026-09-30 UTC · country SK (clicks only) · platform ios · bots excluded",
            cli.StdoutLines[2]);
    }

    [Theory]
    [InlineData("ios", true)]
    [InlineData("unknown", false)]
    public async Task A_platform_that_matched_no_click_points_at_the_consent_mode(string platform, bool named)
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(0, 2, 0, 0, 0.0000m));

        int exit = await cli.RunAsync("stats", "funnel", "--platform", platform);

        Assert.Equal(ExitCodes.Success, exit);
        const string Consent =
            "· No clicks matched --platform: clicks recorded in consent mode off carry no country or platform. `kyberware workspace show` shows the consent mode.";
        if (named)
        {
            Assert.Contains(Consent, cli.StdoutLines);
        }
        else
        {
            Assert.DoesNotContain(Consent, cli.StdoutLines);
        }
    }

    [Fact]
    public async Task The_json_document_embeds_the_funnel_as_the_server_wrote_it()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(21840, 3102, 2511, 812, 0.0372m));

        int exit = await cli.RunAsync("stats", "funnel", "--json", "--include-bots");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal("2026-11-05T17:42:13+00:00", (string?)document["from"]);
        Assert.Equal("2026-12-05T17:42:13+00:00", (string?)document["to"]);
        Assert.Null(document["utc_days"]);
        Assert.Equal("""{"include_bots":true}""", document["filters"]!.ToJsonString());
        Assert.Equal(
            """{"clicks":21840,"installs":3102,"attributed":2511,"conversions":812,"conversion_rate":0.0372}""",
            document["funnel"]!.ToJsonString());
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Single(cli.Requests);
        Assert.EndsWith("&include_bots=true", StatsFixtures.RequestLines(cli)[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_csv_is_one_row_with_the_counted_period()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(21840, 3102, 2511, 812, 0.0372m));

        int exit = await cli.RunAsync("stats", "funnel", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "from,to,clicks,installs,attributed,conversions,conversion_rate",
                "2026-11-05T17:42:13.0000000+00:00,2026-12-05T17:42:13.0000000+00:00,21840,3102,2511,812,0.0372",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_key_without_analytics_read_is_refused()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsTestSupport.Refuse(cli, StatsFixtures.FunnelsPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("stats", "funnel");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([StatsTestSupport.ReadAnalyticsMessage, StatsTestSupport.WhoamiHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_period_keeps_the_usual_translation()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            StatsFixtures.FunnelsPath,
            _ => StatsTestSupport.Invalid("The report parameters are not valid.", "from", "The window must start before it ends."));

        int exit = await cli.RunAsync("stats", "funnel", "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.DoesNotContain("  The report parameters are not valid.", cli.StderrLines);
        Assert.Contains("  from: The window must start before it ends.", cli.StderrLines);
    }

    private static string Bar(long count, long largest) => UnicodeChart.Bar((decimal)count / largest, StatsFormat.BarWidth);

    private static string Padded(long count, long largest) => Bar(count, largest).PadRight(StatsFormat.BarWidth);
}
