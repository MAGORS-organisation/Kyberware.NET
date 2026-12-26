using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Links;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class ReportReaderTests
{
    [Theory]
    [InlineData(nameof(ReportScope.Open), null, "new", "triaged", "confirmed")]
    [InlineData(nameof(ReportScope.All), null, "new", "triaged", "confirmed", "rejected", "resolved")]
    [InlineData(nameof(ReportScope.Closed), null, "rejected", "resolved")]
    [InlineData(nameof(ReportScope.One), "rejected", "rejected")]
    public async Task Each_status_of_the_scope_is_read_in_order_with_the_limit(string scopeName, string? status, params string[] expected)
    {
        ReportScope scope = Enum.Parse<ReportScope>(scopeName);
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A());
        KyberwareApiClient api = await ApiAsync(cli);

        _ = await Reader(api).ReadAsync(new ReportSelection(scope, status, 200), TestContext.Current.CancellationToken);

        Assert.Equal(expected.Select(name => "status=" + name + "&limit=200").ToArray(), AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
        AbuseFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_limit_below_a_page_is_sent_as_given()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath);
        KyberwareApiClient api = await ApiAsync(cli);

        _ = await new ReportReader(api, AbuseApi.TenantReports, AccessDenied.ReadAbuseReports)
            .ReadAsync(new ReportSelection(ReportScope.One, "new", 20), TestContext.Current.CancellationToken);

        Assert.Equal(["status=new&limit=20"], AbuseFixtures.Queries(cli, AbuseFixtures.ReportsPath));
    }

    [Fact]
    public async Task A_rate_limited_status_read_is_waited_out_and_read_again()
    {
        using CliHarness cli = new();
        int newReads = 0;
        cli.AnswerWith(
            HttpMethod.Get,
            AbuseFixtures.QueuePath,
            request => AbuseFixtures.QueryValue(request.RequestUri!, "status") == "new" && Interlocked.Increment(ref newReads) == 1
                ? AbuseFixtures.RateLimited()
                : CliHarness.JsonResponse(HttpStatusCode.OK, AbuseFixtures.Page()));
        KyberwareApiClient api = await ApiAsync(cli);

        _ = await Reader(api).ReadAsync(new ReportSelection(ReportScope.Open, null, 200), TestContext.Current.CancellationToken);

        Assert.Equal(
            ["status=new&limit=200", "status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays.ToArray());
    }

    [Fact]
    public async Task The_reports_of_every_status_are_merged_oldest_first_and_each_once()
    {
        using CliHarness cli = new();
        string sameTime = "2026-11-30T10:00:41+00:00";
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["new"] = [AbuseFixtures.C(), AbuseFixtures.B()],
                ["triaged"] = [AbuseFixtures.Report(AbuseFixtures.ReportB, "triaged", createdAt: "2026-11-30T10:00:52+00:00")],
                ["confirmed"] =
                [
                    AbuseFixtures.Report(AbuseFixtures.ConfirmedId, "confirmed", createdAt: sameTime),
                    AbuseFixtures.A(),
                ],
            });
        KyberwareApiClient api = await ApiAsync(cli);

        ReportRead read = await Reader(api).ReadAsync(new ReportSelection(ReportScope.Open, null, 200), TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { AbuseFixtures.ReportA, AbuseFixtures.ConfirmedId, AbuseFixtures.ReportB, AbuseFixtures.ReportC }.Select(Guid.Parse).ToArray(),
            read.Reports.Select(report => report.Id).ToArray());
        Assert.Equal("new", read.Reports[2].Status);
        Assert.Empty(read.FullStatuses);
        Assert.Equal(200, read.Limit);
    }

    [Fact]
    public async Task A_limit_above_a_page_reads_each_status_page_by_page()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["new"] = AbuseFixtures.Many("new", seed: 1, count: 201),
                ["confirmed"] = AbuseFixtures.Many("confirmed", seed: 3, count: 300),
            });
        KyberwareApiClient api = await ApiAsync(cli);

        ReportRead read = await Reader(api).ReadAsync(new ReportSelection(ReportScope.Open, null, 250), TestContext.Current.CancellationToken);

        string cursor = "&cursor=" + Uri.EscapeDataString(AbuseFixtures.QueuePath + "#200");
        Assert.Equal(
            [
                "status=new&limit=200",
                "status=new&limit=50" + cursor,
                "status=triaged&limit=200",
                "status=confirmed&limit=200",
                "status=confirmed&limit=50" + cursor,
            ],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
        Assert.Equal(451, read.Reports.Count);
        Assert.Equal(["confirmed"], read.FullStatuses.ToArray());
    }

    [Fact]
    public async Task Only_a_status_with_more_reports_than_the_limit_is_full()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["new"] = AbuseFixtures.Many("new", seed: 1, count: 2),
                ["triaged"] = AbuseFixtures.Many("triaged", seed: 2, count: 1),
                ["confirmed"] = AbuseFixtures.Many("confirmed", seed: 3, count: 3),
            });
        KyberwareApiClient api = await ApiAsync(cli);

        ReportRead read = await Reader(api).ReadAsync(new ReportSelection(ReportScope.Open, null, 2), TestContext.Current.CancellationToken);

        Assert.Equal(["confirmed"], read.FullStatuses.ToArray());
        Assert.Equal(5, read.Reports.Count);
    }

    [Fact]
    public async Task A_403_becomes_the_refusal_the_reader_was_given()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        KyberwareApiClient api = await ApiAsync(cli);
        CliException refusal = new("refused", ExitCodes.Unauthorized);
        List<Exception?> causes = [];
        ReportReader reader = new(api, AbuseApi.TriageQueue, cause =>
        {
            causes.Add(cause);
            return refusal;
        });

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => reader.ReadAsync(new ReportSelection(ReportScope.Open, null, 200), TestContext.Current.CancellationToken));

        Assert.Same(refusal, error);
        KyberwareApiException cause = Assert.IsType<KyberwareApiException>(Assert.Single(causes));
        Assert.Equal(403, cause.StatusCode);
    }

    [Fact]
    public async Task A_400_shows_the_servers_detail_and_its_field_error()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.ReportsPath, _ => AbuseFixtures.UnknownStatus());
        KyberwareApiClient api = await ApiAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new ReportReader(api, AbuseApi.TenantReports, AccessDenied.ReadAbuseReports)
                .ReadAsync(new ReportSelection(ReportScope.One, "new", 200), TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "The server rejected the request because some values are not valid.",
                "The status filter is not a known report status.",
                "status: Known statuses: new, triaged, confirmed, rejected, resolved."),
            error.Message);
        Assert.Equal("Correct the listed values and run the command again.", error.Hint);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task Another_failure_is_left_to_the_translator()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.InternalServerError));
        KyberwareApiClient api = await ApiAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => Reader(api).ReadAsync(new ReportSelection(ReportScope.Open, null, 200), TestContext.Current.CancellationToken));

        Assert.Equal(500, error.StatusCode);
    }

    private static ReportReader Reader(KyberwareApiClient api) =>
        new(api, AbuseApi.TriageQueue, cause => AccessDenied.InstanceOperator(OperatorActions.Decide, cause));

    private static async Task<KyberwareApiClient> ApiAsync(CliHarness cli) => (await LinkTestSupport.SignedInAsync(cli, "status")).Api;
}
