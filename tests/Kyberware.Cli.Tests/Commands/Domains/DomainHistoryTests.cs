using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using static Kyberware.Cli.Tests.Commands.Domains.DomainTestSupport;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainHistoryTests
{
    private const string Newest = "2026-11-30T09:00:00+00:00";

    private const string Older = "2026-11-29T09:00:00+00:00";

    private const string Oldest = "2026-11-28T09:00:00+00:00";

    [Fact]
    public async Task Rows_are_grouped_into_runs_with_one_cell_per_kind()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerHistory(cli, [.. WorkspaceFixtures.RunRecords(Newest, aasa: "failed"), .. WorkspaceFixtures.RunRecords(Older)]);

        int exit = await cli.RunAsync("domains", "history", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(3, lines.Length);
        Assert.Equal(["Checked", "DNS", "HTTPS", "Apple file", "Android file"], Cells(lines[0]));
        Assert.Equal(["2026-11-30 09:00", "ok", "ok", "failed (HTTP 404)", "ok"], Cells(lines[1]));
        Assert.Equal(["2026-11-29 09:00", "ok", "ok", "ok", "ok"], Cells(lines[2]));
        Assert.Equal(["! Apple file has failed in every check since 2026-11-30 09:00 (1 check)."], cli.StderrLines);
        AssertNoKeyOnReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_cell_names_the_http_status_of_a_problem_and_a_redirect()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerHistory(
            cli,
            [
                WorkspaceFixtures.RecordObject("dns", "ok", Newest),
                WorkspaceFixtures.RecordObject("tls", "ok", Newest, httpStatus: 200),
                WorkspaceFixtures.RecordObject("aasa", "failed", Newest, httpStatus: 301, redirectCount: 1),
                WorkspaceFixtures.RecordObject("assetlinks", "warning", Newest, httpStatus: 200),
                WorkspaceFixtures.RecordObject("dns", "ok", Older),
                WorkspaceFixtures.RecordObject("tls", "failed", Older),
            ]);

        int exit = await cli.RunAsync("domains", "history", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["2026-11-30 09:00", "ok", "ok", "failed (HTTP 301) (redirected)", "warning (HTTP 200)"],
            Cells(cli.StdoutLines[1]));
        Assert.Equal(["2026-11-29 09:00", "ok", "failed", "-", "-"], Cells(cli.StdoutLines[2]));
    }

    [Fact]
    public async Task A_streak_back_to_the_oldest_run_says_at_least()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerHistory(
            cli,
            [
                .. WorkspaceFixtures.RunRecords(Newest, aasa: "failed", assetlinks: "warning"),
                .. WorkspaceFixtures.RunRecords(Older, aasa: "failed", assetlinks: "warning"),
                .. WorkspaceFixtures.RunRecords(Oldest, aasa: "failed"),
            ]);

        int exit = await cli.RunAsync("domains", "history", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! Apple file has failed in every check since at least 2026-11-28 09:00 (3 checks).",
                "! Android file has had a warning in every check since 2026-11-29 09:00 (2 checks).",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_kind_that_recovered_gets_no_warning()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerHistory(cli, [.. WorkspaceFixtures.RunRecords(Newest), .. WorkspaceFixtures.RunRecords(Older, tls: "failed")]);

        int exit = await cli.RunAsync("domains", "history", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData(50, null)]
    [InlineData(51, "· There are older results. Show more with --limit, at most 5000.")]
    public async Task Without_a_limit_the_newest_200_results_are_shown(int runs, string? note)
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        cli.AnswerPages(WorkspaceFixtures.VerificationsPath(), Runs(runs));

        int exit = await cli.RunAsync("domains", "history", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(note is null ? 51 : 52, lines.Length);
        Assert.Equal(["2026-11-28 08:00", "ok", "ok", "ok", "ok"], Cells(lines[50]));
        if (note is not null)
        {
            Assert.Equal(note, lines[^1]);
        }

        Assert.Empty(cli.StderrLines);
        Assert.Equal("?limit=200", Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.VerificationsPath())).Uri.Query);
    }

    [Fact]
    public async Task A_run_that_the_limit_cuts_has_no_result_for_the_other_kinds()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        cli.AnswerPages(WorkspaceFixtures.VerificationsPath(), Runs(2));

        int exit = await cli.RunAsync("domains", "history", "go.example.com", "--limit", "6");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(4, lines.Length);
        Assert.Equal(["2026-11-30 08:00", "ok", "ok", "-", "-"], Cells(lines[2]));
        Assert.Equal("· There are older results. Show more with --limit, at most 5000.", lines[3]);
        Assert.Equal("?limit=6", Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.VerificationsPath())).Uri.Query);
    }

    [Fact]
    public async Task The_largest_limit_reads_page_by_page_and_offers_no_larger_one()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        cli.AnswerPages(WorkspaceFixtures.VerificationsPath(), Runs(1251));

        int exit = await cli.RunAsync("domains", "history", "go.example.com", "--limit", "5000", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(5000, JsonNode.Parse(cli.Stdout)!.AsArray().Count);
        Assert.Equal(["· There are older results."], cli.StderrLines);
        Assert.Equal(25, cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.VerificationsPath()).Count);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("5001")]
    public async Task A_limit_out_of_range_is_refused_before_any_request(string limit)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("domains", "history", "go.example.com", "--limit", limit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --limit must be between 1 and 5000.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_domain_never_checked_names_the_check()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerHistory(cli, []);

        int exit = await cli.RunAsync("domains", "history", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["· go.example.com has not been checked yet. Check it with `kyberware domains verify go.example.com`."],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Json_prints_the_rows_as_returned_and_still_warns()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerHistory(cli, [.. WorkspaceFixtures.RunRecords(Newest, aasa: "failed"), .. WorkspaceFixtures.RunRecords(Older)]);

        int exit = await cli.RunAsync("domains", "history", "go.example.com", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray rows = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(8, rows.Count);
        Assert.Equal("aasa", rows[2]!["kind"]!.GetValue<string>());
        Assert.Equal("failed", rows[2]!["status"]!.GetValue<string>());
        Assert.Equal(404, rows[2]!["http_status"]!.GetValue<int>());
        Assert.Equal(0, rows[2]!["redirect_count"]!.GetValue<int>());
        Assert.Null(rows[0]!["http_status"]);
        Assert.Equal(["! Apple file has failed in every check since 2026-11-30 09:00 (1 check)."], cli.StderrLines);
    }

    [Fact]
    public async Task Csv_has_one_row_per_record()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerHistory(cli, WorkspaceFixtures.RunRecords(Newest, aasa: "failed"));

        int exit = await cli.RunAsync("domains", "history", "go.example.com", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        const string At = "2026-11-30T09:00:00.0000000+00:00";
        Assert.Equal(
            [
                "checked_at,kind,status,http_status,redirect_count",
                At + ",dns,ok,,0",
                At + ",tls,ok,,0",
                At + ",aasa,failed,404,0",
                At + ",assetlinks,ok,200,0",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_history_gets_the_read_domains_message()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.VerificationsPath());

        int exit = await cli.RunAsync("domains", "history", "go.example.com", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(ReadDomainsMessage, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(
            "  The server answered GET " + WorkspaceFixtures.VerificationsPath()
                + " with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            cli.StderrLines);
        Assert.Contains(WhoamiHint, cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_list_domains_gets_the_read_domains_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "history", "go.example.com");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ReadDomainsMessage, WhoamiHint], cli.StderrLines);
    }

    /// <summary>The results of checks without a fault, one check each hour before 2026-11-30 09:00 UTC, newest first.</summary>
    private static JsonObject[] Runs(int count)
    {
        DateTimeOffset start = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        return
        [
            .. Enumerable.Range(0, count).SelectMany(run => WorkspaceFixtures.RunRecords(
                start.AddHours(-run).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture))),
        ];
    }

    /// <summary>Answers the history of the fixture domain with the rows, newest first as given.</summary>
    private static void AnswerHistory(CliHarness cli, JsonObject[] records) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.VerificationsPath(), HttpStatusCode.OK, WorkspaceFixtures.Verifications(records));
}
