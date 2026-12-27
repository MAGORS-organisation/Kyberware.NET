using System.Net;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Stats;
using Kyberware.Cli.Tests.Links;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsReaderTests
{
    private static readonly DateTimeOffset Now = StatsFixtures.Now;

    [Fact]
    public async Task The_time_series_is_read_once_per_part_with_the_grain_and_merged()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerByFrom(
            cli,
            StatsFixtures.TimeSeriesPath,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["2026-09-07T00:00:00Z"] = AnalyticsFixtures.TimeSeries(
                    "week",
                    [AnalyticsFixtures.PointObject(Utc(2026, 11, 30), 100, 10, 1)],
                    AnalyticsFixtures.FunnelObject(1000, 100, 90, 10, 0.0100m)),
                ["2026-12-05T00:00:00Z"] = AnalyticsFixtures.TimeSeries(
                    "week",
                    [AnalyticsFixtures.PointObject(Utc(2026, 11, 30), 50, 5, 1)],
                    AnalyticsFixtures.FunnelObject(500, 50, 40, 5, 0.0100m)),
            });
        StatsReader reader = new(await ApiAsync(cli));

        StatsSeries series = await reader.TimeSeriesAsync(Plan90Days(), AnalyticsFilter.None, "week", TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "GET /api/v1/analytics/timeseries?from=2026-09-07T00:00:00Z&to=2026-12-05T00:00:00Z&grain=week",
                "GET /api/v1/analytics/timeseries?from=2026-12-05T00:00:00Z&to=2026-12-05T17:42:13Z&grain=week",
            ],
            StatsFixtures.RequestLines(cli));
        Assert.Equal(new FunnelSummary(1500, 150, 130, 15, 0.0100m), series.Totals);
        Assert.Equal(2, series.PartTotals.Count);
        TimeSeriesPoint week = Assert.Single(series.Points);
        Assert.Equal(150, week.Clicks);
        Assert.Equal("week", series.Grain);
        StatsFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task The_filters_come_before_the_parameters_of_the_report()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, AnalyticsFixtures.Breakdown("country"));
        StatsReader reader = new(await ApiAsync(cli));
        AnalyticsFilter filter = new("7319422148110589953", Guid.Parse("0193a7c2-0000-7000-8000-00000000c001"), "SK", "bot", true, "label", "never sent");

        _ = await reader.BreakdownAsync(PlanLastWeek(), filter, "country", null, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "GET /api/v1/analytics/breakdown?from=2026-11-28T17:42:13Z&to=2026-12-05T17:42:13Z&link_id=7319422148110589953"
                    + "&campaign_id=0193a7c2-0000-7000-8000-00000000c001&country=SK&platform=bot&include_bots=true&dimension=country&limit=5000",
            ],
            StatsFixtures.RequestLines(cli));
        Assert.DoesNotContain(cli.Requests, request => request.Uri.OriginalString.Contains("never", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rate_limited_read_is_waited_out_and_read_again()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsTestSupport.RateLimitedOnce(cli, StatsFixtures.FunnelsPath, AnalyticsFixtures.Funnel(10, 1, 1, 0, 0.0000m));
        StatsReader reader = new(await ApiAsync(cli));

        FunnelSummary funnel = await reader.FunnelAsync(PlanLastWeek(), AnalyticsFilter.None, TestContext.Current.CancellationToken);

        Assert.Equal(10, funnel.Clicks);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, StatsFixtures.FunnelsPath).Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays.ToArray());
    }

    [Fact]
    public async Task A_refusal_says_that_the_key_may_not_read_statistics()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.Forbid(cli, StatsFixtures.TimeSeriesPath);
        StatsReader reader = new(await ApiAsync(cli));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => reader.TimeSeriesAsync(PlanLastWeek(), AnalyticsFilter.None, "day", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("This API key may not read statistics: that needs a key with the analytics:read scope.", error.Message);
        Assert.Equal(AccessDenied.Hint, error.Hint);
        Assert.NotNull(error.Access);
        KyberwareApiException cause = Assert.IsType<KyberwareApiException>(error.InnerException);
        Assert.Equal(403, cause.StatusCode);
    }

    [Fact]
    public async Task A_refused_breakdown_shows_the_servers_detail()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.AnswerWith(
            HttpMethod.Get,
            StatsFixtures.BreakdownPath,
            _ => StatsTestSupport.Invalid(
                "The requested breakdown dimension is not supported.",
                "dimension",
                "Supported dimensions: country, region, platform, os_family, device_class, channel, language, referrer_host, decision, link, campaign, ab_bucket."));
        StatsReader reader = new(await ApiAsync(cli));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => reader.BreakdownAsync(PlanLastWeek(), AnalyticsFilter.None, "city", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "The server rejected the request because some values are not valid.",
                "The requested breakdown dimension is not supported.",
                "dimension: Supported dimensions: country, region, platform, os_family, device_class, channel, language, referrer_host, decision, link, campaign, ab_bucket."),
            error.Message);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task A_refused_funnel_keeps_the_usual_translation_without_the_detail()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.AnswerWith(
            HttpMethod.Get,
            StatsFixtures.FunnelsPath,
            _ => StatsTestSupport.Invalid("The report parameters are not valid.", "from", "The window must start before it ends."));
        StatsReader reader = new(await ApiAsync(cli));

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => reader.FunnelAsync(PlanLastWeek(), AnalyticsFilter.None, TestContext.Current.CancellationToken));

        Assert.Equal(400, error.StatusCode);
        string message = ProblemTranslator.Translate(error).Message;
        Assert.DoesNotContain("The report parameters are not valid.", message, StringComparison.Ordinal);
        Assert.Contains("from: The window must start before it ends.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_time_series_keeps_the_usual_translation_too()
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.AnswerWith(
            HttpMethod.Get,
            StatsFixtures.TimeSeriesPath,
            _ => StatsTestSupport.Invalid("The report parameters are not valid.", "grain", "The grain must be hour, day, week or month."));
        StatsReader reader = new(await ApiAsync(cli));

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => reader.TimeSeriesAsync(PlanLastWeek(), AnalyticsFilter.None, "day", TestContext.Current.CancellationToken));

        Assert.DoesNotContain("The report parameters are not valid.", ProblemTranslator.Translate(error).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_time_series_without_totals_is_an_answer_this_version_cannot_read()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.TimeSeriesPath,
            AnalyticsFixtures.TimeSeries("day", [AnalyticsFixtures.PointObject(Utc(2026, 12, 5), 1, 0, 0)]));
        StatsReader reader = new(await ApiAsync(cli));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => reader.TimeSeriesAsync(PlanLastWeek(), AnalyticsFilter.None, "day", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("A time series without totals that this version of the Kyberware CLI cannot read.", error.Message);
        Assert.Equal(KyberwareApiClient.VersionHint, error.Hint);
    }

    [Fact]
    public async Task A_part_of_5000_rows_may_have_been_cut()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, StatsFixtures.FullPage("country"));
        StatsReader reader = new(await ApiAsync(cli));

        StatsBreakdown breakdown = await reader.BreakdownAsync(PlanLastWeek(), AnalyticsFilter.None, "country", null, TestContext.Current.CancellationToken);

        Assert.False(breakdown.Complete);
        Assert.Equal(5000, breakdown.Rows.Count);
        Assert.Equal("country", breakdown.Dimension);
    }

    [Theory]
    [InlineData(3000, true)]
    [InlineData(5000, false)]
    [InlineData(2500, true)]
    public async Task With_the_totals_of_the_parts_rows_that_add_up_to_less_were_cut(long totalClicks, bool complete)
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown(
                "channel",
                AnalyticsFixtures.RowObject("browser", 1000, 0),
                AnalyticsFixtures.RowObject("in_app_ig", 1000, 0),
                AnalyticsFixtures.RowObject("in_app_fb", 1000, 0)));
        StatsReader reader = new(await ApiAsync(cli));
        FunnelSummary[] totals = [new FunnelSummary(totalClicks, 0, 0, 0, 0m)];

        StatsBreakdown breakdown = await reader.BreakdownAsync(PlanLastWeek(), AnalyticsFilter.None, "channel", totals, TestContext.Current.CancellationToken);

        Assert.Equal(complete, breakdown.Complete);
    }

    [Fact]
    public async Task The_parts_of_a_breakdown_are_merged_and_ranked()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerByFrom(
            cli,
            StatsFixtures.BreakdownPath,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["2026-09-07T00:00:00Z"] = AnalyticsFixtures.Breakdown("country", AnalyticsFixtures.RowObject("SK", 10, 1), AnalyticsFixtures.RowObject("CZ", 9, 1)),
                ["2026-12-05T00:00:00Z"] = AnalyticsFixtures.Breakdown("country", AnalyticsFixtures.RowObject("CZ", 5, 0, ("EUR", 2.5000m))),
            });
        StatsReader reader = new(await ApiAsync(cli));

        StatsBreakdown breakdown = await reader.BreakdownAsync(Plan90Days(), AnalyticsFilter.None, "country", null, TestContext.Current.CancellationToken);

        Assert.Equal(["CZ 14 1 [EUR=2.5000]", "SK 10 1 []"], StatsFixtures.Texts(breakdown.Rows));
        Assert.True(breakdown.Complete);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, StatsFixtures.BreakdownPath).Count);
    }

    /// <summary>
    /// A server before <c>1.0.0-b1</c> adds the amounts of all currencies in <c>value</c>. Without <c>values</c>, the table
    /// would show no amounts and no error.
    /// </summary>
    [Fact]
    public async Task A_breakdown_without_the_amounts_by_currency_is_an_answer_this_version_cannot_read()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerJson(cli, StatsFixtures.BreakdownPath, """{"dimension":"country","rows":[{"key":"SK","clicks":2,"installs":2,"value":125.5}]}""");
        StatsReader reader = new(await ApiAsync(cli));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => reader.BreakdownAsync(PlanLastWeek(), AnalyticsFilter.None, "country", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.EndsWith("answered GET /api/v1/analytics/breakdown with a response this version of the CLI cannot read.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_quality_is_one_read_of_the_whole_period_without_the_filters_of_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());
        StatsReader reader = new(await ApiAsync(cli));
        TimeWindow window = new(Utc(2026, 9, 7), Now);
        AnalyticsFilter filter = new(LinkFixtures.LinkId, null, "SK", "ios", IncludeBots: true);

        AttributionQualityResponse quality = await reader.QualityAsync(window, filter, TestContext.Current.CancellationToken);

        Assert.Equal(5088, quality.Deterministic);
        Assert.Equal(
            ["GET /api/v1/analytics/attribution-quality?from=2026-09-07T00:00:00Z&to=2026-12-05T17:42:13Z&link_id=" + LinkFixtures.LinkId + "&platform=ios"],
            StatsFixtures.RequestLines(cli));
    }

    [Fact]
    public async Task The_workspace_of_the_heading_is_read_with_the_rate_limit_waited_out()
    {
        using CliHarness cli = StatsFixtures.Harness();
        StatsTestSupport.RateLimitedOnce(cli, StatsFixtures.TenantPath, CliHarness.TenantJson);
        StatsReader reader = new(await ApiAsync(cli));

        TenantResponse? workspace = await reader.WorkspaceAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(workspace);
        Assert.Equal("Acme Corp", workspace.Name);
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays.ToArray());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_workspace_the_key_may_not_read_is_left_out(HttpStatusCode status)
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.AnswerStatus(StatsFixtures.TenantPath, status);
        StatsReader reader = new(await ApiAsync(cli));

        Assert.Null(await reader.WorkspaceAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 401)]
    [InlineData(HttpStatusCode.InternalServerError, 500)]
    public async Task Any_other_failure_of_the_workspace_read_propagates(HttpStatusCode status, int code)
    {
        using CliHarness cli = StatsFixtures.Harness();
        cli.AnswerStatus(StatsFixtures.TenantPath, status);
        StatsReader reader = new(await ApiAsync(cli));

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => reader.WorkspaceAsync(TestContext.Current.CancellationToken));

        Assert.Equal(code, error.StatusCode);
    }

    private static StatsPlan PlanLastWeek() => StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(7), Now), Now, StatsFixtures.Bratislava);

    private static StatsPlan Plan90Days() => StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(90), Now), Now, StatsFixtures.Bratislava);

    private static DateTimeOffset Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);

    private static async Task<KyberwareApiClient> ApiAsync(CliHarness cli) => (await LinkTestSupport.SignedInAsync(cli, "stats", "summary")).Api;
}
