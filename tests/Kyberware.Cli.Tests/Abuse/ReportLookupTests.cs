using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class ReportLookupTests
{
    private const string NotFoundHint = "`kyberware abuse queue --all` lists the reports; add --json to see their whole ids.";

    [Fact]
    public async Task The_tail_finds_an_open_report_among_reports_that_share_their_head()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            AbuseFixtures.A(),
            AbuseFixtures.B(),
            AbuseFixtures.Report(AbuseFixtures.TriagedId, "triaged", reason: "malware"));
        ReportReader queue = await QueueAsync(cli);

        AbuseReportDetailResponse report = await ReportLookup.FindAsync(queue, AbuseFixtures.ShortB, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(AbuseFixtures.ReportB), report.Id);
        Assert.Equal(
            ["status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
    }

    [Fact]
    public async Task The_shared_head_matches_nothing()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A(), AbuseFixtures.B());
        ReportReader queue = await QueueAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ReportLookup.FindAsync(queue, "01a22be6", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("No abuse report has an id that ends with 01a22be6.", error.Message);
        Assert.Equal(NotFoundHint, error.Hint);
    }

    [Fact]
    public async Task A_report_found_only_among_the_closed_ones_is_found_after_the_open_read()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            AbuseFixtures.B(),
            AbuseFixtures.Report(AbuseFixtures.ResolvedId, "resolved", resolutionNote: "Removed by the workspace."));
        ReportReader queue = await QueueAsync(cli);

        AbuseReportDetailResponse report = await ReportLookup.FindAsync(queue, "4d5e6f708192", TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(AbuseFixtures.ResolvedId), report.Id);
        Assert.Equal(
            ["status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200", "status=rejected&limit=200", "status=resolved&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
    }

    [Fact]
    public async Task A_report_behind_200_older_ones_is_found()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["new"] = [.. AbuseFixtures.Many("new", seed: 1, count: 200), AbuseFixtures.B()],
            });
        ReportReader queue = await QueueAsync(cli);

        AbuseReportDetailResponse report = await ReportLookup.FindAsync(queue, AbuseFixtures.ShortB, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(AbuseFixtures.ReportB), report.Id);
    }

    [Fact]
    public async Task Nothing_matching_while_a_status_is_full_asks_for_the_whole_id()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal) { ["new"] = AbuseFixtures.Many("new", seed: 1, count: 10_001) });
        ReportReader queue = await QueueAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ReportLookup.FindAsync(queue, AbuseFixtures.ShortA, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("None of the abuse reports that the CLI reads has an id that ends with 3a2c1d57.", error.Message);
        Assert.Equal(
            "Name the report by its whole id: the CLI reads only the oldest 10,000 reports of each status, and there are more new reports.",
            error.Hint);
    }

    [Fact]
    public async Task Every_full_status_is_named_in_the_order_of_the_statuses()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["resolved"] = AbuseFixtures.Many("resolved", seed: 5, count: 10_001),
                ["new"] = AbuseFixtures.Many("new", seed: 1, count: 10_001),
            });
        ReportReader queue = await QueueAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ReportLookup.FindAsync(queue, AbuseFixtures.ShortA, TestContext.Current.CancellationToken));

        Assert.Equal(
            "Name the report by its whole id: the CLI reads only the oldest 10,000 reports of each status, and there are more new and resolved reports.",
            error.Hint);
    }

    [Fact]
    public async Task Two_reports_with_the_same_tail_are_listed_by_their_whole_ids()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            AbuseFixtures.Report(AbuseFixtures.CoffeeOne),
            AbuseFixtures.Report(AbuseFixtures.CoffeeTwo, "triaged", createdAt: "2026-12-01T08:00:00+00:00"));
        ReportReader queue = await QueueAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ReportLookup.FindAsync(queue, AbuseFixtures.CoffeeTail, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "Several abuse reports have ids that end with c0ffee00: " + AbuseFixtures.CoffeeOne + ", " + AbuseFixtures.CoffeeTwo + ".",
            error.Message);
        Assert.Equal("Name the report by its whole id.", error.Hint);
        Assert.Equal(3, cli.RequestsTo(HttpMethod.Get, AbuseFixtures.QueuePath).Count);
    }

    [Fact]
    public async Task A_refused_queue_is_the_decide_refusal()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        ReportReader queue = await QueueAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ReportLookup.FindAsync(queue, AbuseFixtures.ShortA, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "This API key may not decide abuse reports: that needs an owner key with the tenants:write scope in the workspace that operates this Kyberware server.",
            error.Message);
        Assert.Equal("`kyberware whoami` shows the key in use.", error.Hint);
        Assert.True(error.Access?.InstanceOperator);
    }

    private static async Task<ReportReader> QueueAsync(CliHarness cli)
    {
        KyberwareApiClient api = (await LinkTestSupport.SignedInAsync(cli, "status")).Api;
        return new ReportReader(api, AbuseApi.TriageQueue, cause => AccessDenied.InstanceOperator(OperatorActions.Decide, cause));
    }
}
