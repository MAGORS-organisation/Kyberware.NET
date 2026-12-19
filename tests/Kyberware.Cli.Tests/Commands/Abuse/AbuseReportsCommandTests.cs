using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Infrastructure;

namespace Kyberware.Cli.Tests.Commands.Abuse;

public sealed class AbuseReportsCommandTests
{
    private const string Footer = "· 3 reports · full texts: --output yaml · for scripts: --json";

    [Fact]
    public async Task The_open_reports_are_listed_with_their_links_received_times_and_excerpts()
    {
        using CliHarness cli = new() { LocalTimeZone = FixedTimeProvider.CentralTestZone() };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath, AbuseFixtures.A(), AbuseFixtures.B(), AbuseFixtures.C());
        AbuseFixtures.AnswerLink(cli, quarantined: true);
        AbuseFixtures.AnswerLink(cli, AbuseFixtures.OtherLinkId, "winter");

        int exit = await cli.RunAsync("abuse", "reports");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.ReportsPath));
        Assert.Equal(
            [
                AbuseFixtures.ReportsPath, AbuseFixtures.ReportsPath, AbuseFixtures.ReportsPath,
                "/api/v1/links/" + AbuseFixtures.LinkId, "/api/v1/links/" + AbuseFixtures.OtherLinkId,
            ],
            cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal(["ID", "Received", "Link", "Reason", "Status", "Details"], AbuseFixtures.Cells(lines[0]));
        Assert.Equal(
            ["3a2c1d57", "2026-11-30 11:00", "go.example.com/autumn (quarantined)", "phishing", "confirmed", AbuseFixtures.ExcerptA],
            AbuseFixtures.Cells(lines[1]));
        Assert.Equal(
            ["7f4b8a06", "2026-11-30 11:00", "go.example.com/autumn (quarantined)", "phishing", "new", AbuseFixtures.DetailsB],
            AbuseFixtures.Cells(lines[2]));
        Assert.Equal(["5e0b9c21", "2026-12-01 09:12", "go.example.com/winter", "spam", "new", "-"], AbuseFixtures.Cells(lines[3]));
        Assert.Equal(Footer, lines[4]);
        Assert.Empty(cli.StderrLines);
        AbuseFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task One_status_is_read_alone_and_json_carries_the_reports_without_lookups()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath, AbuseFixtures.A());

        int exit = await cli.RunAsync("abuse", "reports", "--status", "Confirmed", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["status=confirmed&limit=200"], AbuseFixtures.Queries(cli, AbuseFixtures.ReportsPath));
        Assert.Single(cli.Requests);
        JsonArray reports = Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(new JsonArray(AbuseFixtures.A()).ToJsonString()), reports), cli.Stdout);
        Assert.Equal(AbuseFixtures.DetailsA, (string?)reports[0]!["details"]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task All_reads_the_five_statuses_and_yaml_carries_the_whole_texts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.ReportsPath,
            AbuseFixtures.A(),
            AbuseFixtures.Report(AbuseFixtures.ResolvedId, "resolved", resolutionNote: "The page was removed.\nCase closed."));

        int exit = await cli.RunAsync("abuse", "reports", "--all", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200", "status=rejected&limit=200", "status=resolved&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.ReportsPath));
        Assert.Contains("  details: \"The page asks for my bank password and\\nthen sends it to a server abroad.\"", cli.StdoutLines);
        Assert.Contains("  resolution_note: \"The page was removed.\\nCase closed.\"", cli.StdoutLines);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath.StartsWith("/api/v1/links/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_limit_is_sent_per_status()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath);

        int exit = await cli.RunAsync("abuse", "reports", "--limit", "20");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["status=new&limit=20", "status=triaged&limit=20", "status=confirmed&limit=20"],
            AbuseFixtures.Queries(cli, AbuseFixtures.ReportsPath));
    }

    [Theory]
    [InlineData("✗ Use either --all or --status, not both.", "--all", "--status", "new")]
    [InlineData("✗ \"open\" is not a known status. Use one of: new, triaged, confirmed, rejected, resolved.", "--status", "open")]
    [InlineData("✗ --limit must be between 1 and 200.", "--limit", "0")]
    [InlineData("✗ --limit must be between 1 and 200.", "--limit", "201")]
    public async Task Usage_errors_are_reported_before_anything_else(string message, params string[] options)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["abuse", "reports", .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal([message], cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_key_typed_as_a_status_is_redacted()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("abuse", "reports", "--status", CliHarness.ApiKey);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.StartsWith("✗ \"[redacted]\" is not a known status.", cli.StderrLines[0], StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task More_than_20_links_and_a_failed_lookup_are_explained_before_the_footer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string[] linkIds = Enumerable.Range(1, 21).Select(index => (7319422148110589953L + index).ToString(CultureInfo.InvariantCulture)).ToArray();
        JsonObject[] reports =
        [
            .. linkIds.Select((linkId, index) => AbuseFixtures.Report(
                string.Create(CultureInfo.InvariantCulture, $"01a22be6-0000-7000-8000-{index:x12}"),
                createdAt: string.Create(CultureInfo.InvariantCulture, $"2026-11-30T10:{index:00}:00+00:00"),
                linkId: linkId)),
        ];
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath, reports);
        foreach (string linkId in linkIds.Skip(1))
        {
            AbuseFixtures.AnswerLink(cli, linkId, "slug" + linkId[^2..]);
        }

        int exit = await cli.RunAsync("abuse", "reports", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(20, cli.Requests.Count(request => request.Uri.AbsolutePath.StartsWith("/api/v1/links/", StringComparison.Ordinal)));
        string[] lines = cli.StdoutLines;
        Assert.Equal(linkIds[0], AbuseFixtures.Cells(lines[1])[2]);
        Assert.Equal("go.example.com/slug55", AbuseFixtures.Cells(lines[2])[2]);
        Assert.Equal(linkIds[20], AbuseFixtures.Cells(lines[21])[2]);
        Assert.Equal(
            [
                "· Only the first 20 links were looked up, so the other rows show link ids.",
                "· Some links could not be read, so those rows show link ids.",
                "· 21 reports · full texts: --output yaml · for scripts: --json",
            ],
            lines[^3..]);
        Assert.Contains("Could not read link " + linkIds[0] + " (HTTP 404).", cli.StderrLines);
    }

    [Fact]
    public async Task Every_link_read_means_no_notice_and_one_report_a_singular_footer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath, AbuseFixtures.B());
        AbuseFixtures.AnswerLink(cli);

        int exit = await cli.RunAsync("abuse", "reports");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("go.example.com/autumn", AbuseFixtures.Cells(cli.StdoutLines[1])[2]);
        Assert.Equal(["· 1 report · full texts: --output yaml · for scripts: --json"], cli.StdoutLines[2..]);
    }

    [Fact]
    public async Task A_401_on_a_lookup_ends_the_command()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath, AbuseFixtures.B());
        cli.AnswerWith(HttpMethod.Get, "/api/v1/links/" + AbuseFixtures.LinkId, _ => AbuseFixtures.Status(HttpStatusCode.Unauthorized));

        int exit = await cli.RunAsync("abuse", "reports");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(cli.Stdout);
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--output", "yaml")]
    [InlineData("--output", "csv")]
    public async Task Machine_formats_make_no_lookup(params string[] format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath, AbuseFixtures.A(), AbuseFixtures.C());

        int exit = await cli.RunAsync(["abuse", "reports", .. format]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.All(cli.Requests, request => Assert.Equal(AbuseFixtures.ReportsPath, request.Uri.AbsolutePath));
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData("· There are no open abuse reports against the links of this workspace.")]
    [InlineData("· There are no rejected abuse reports against the links of this workspace.", "--status", "rejected")]
    [InlineData("· There are no abuse reports against the links of this workspace.", "--all")]
    public async Task An_empty_list_says_which_reports_there_are_none_of(string message, params string[] options)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath);

        int exit = await cli.RunAsync(["abuse", "reports", .. options]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([message], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.All(cli.Requests, request => Assert.Equal(AbuseFixtures.ReportsPath, request.Uri.AbsolutePath));
    }

    [Fact]
    public async Task A_full_status_is_warned_about_after_the_table()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.ReportsPath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal) { ["new"] = AbuseFixtures.FullPage("new", seed: 1) });
        AbuseFixtures.AnswerLink(cli, AbuseFixtures.OtherLinkId, "winter");

        int exit = await cli.RunAsync("abuse", "reports");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 200 reports · full texts: --output yaml · for scripts: --json", cli.StdoutLines[^1]);
        Assert.Equal(
            [
                "! Only the oldest 200 new reports are shown: the server lists reports oldest first and cannot page further, "
                    + "so newer ones may be missing.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_full_status_below_200_is_warned_about_in_json_on_standard_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.ReportsPath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal) { ["triaged"] = AbuseFixtures.FullPage("triaged", seed: 2, count: 5) });

        int exit = await cli.RunAsync("abuse", "reports", "--limit", "5", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(5, Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout)).Count);
        Assert.Equal(
            ["! Only the oldest 5 triaged reports are shown, so newer ones may be missing. Add a larger --limit, at most 200, to see more."],
            cli.StderrLines);
    }

    [Fact]
    public async Task Csv_carries_whole_ids_iso_times_and_texts_a_spreadsheet_never_evaluates()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.ReportsPath,
            AbuseFixtures.Report(
                AbuseFixtures.ReportA,
                "confirmed",
                details: AbuseFixtures.Hyperlink,
                resolutionNote: "=1+1",
                resolvedAt: "2026-11-30T12:00:00+00:00",
                hasContact: true),
            AbuseFixtures.Report(
                AbuseFixtures.ReportB,
                createdAt: "2026-11-30T10:00:52+00:00",
                details: "First line\r\n\u001B[2J second\tline"));

        int exit = await cli.RunAsync("abuse", "reports", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "id,link_id,reason,status,created_at,resolved_at,has_reporter_contact,details,resolution_note\r\n"
                + AbuseFixtures.ReportA + "," + AbuseFixtures.LinkId + ",phishing,confirmed,2026-11-30T10:00:41.0000000+00:00,"
                + "2026-11-30T12:00:00.0000000+00:00,true,\"'=HYPERLINK(\"\"https://evil.example/\"\",\"\"Click\"\")\",'=1+1\r\n"
                + AbuseFixtures.ReportB + "," + AbuseFixtures.LinkId + ",phishing,new,2026-11-30T10:00:52.0000000+00:00,,false,"
                + "\"First line\n\uFFFD[2J second line\",\r\n",
            cli.Stdout);
        Assert.DoesNotContain("short_url", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_that_may_not_read_abuse_reports_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.ReportsPath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "reports", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            "✗ This API key may not read abuse reports: that needs a key with the links:read scope.",
            cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(AbuseFixtures.WhoamiHint, cli.StderrLines);
        Assert.Contains(
            cli.StderrLines,
            line => line.StartsWith("  The server answered GET " + AbuseFixtures.ReportsPath + " with HTTP 403", StringComparison.Ordinal));
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_token_session_gets_the_refusal_worded_for_its_role()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.ReportsPath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access => ("This sign-in may not " + access.Action + ".", "Ask an owner of the workspace."),
            forTokenStatus: null);

        int exit = await cli.RunAsync("abuse", "reports");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(["✗ This sign-in may not read abuse reports.", "  Ask an owner of the workspace."], cli.StderrLines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_400_shows_the_servers_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.ReportsPath, _ => AbuseFixtures.UnknownStatus());

        int exit = await cli.RunAsync("abuse", "reports");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                AbuseFixtures.ValidationFailedSentence,
                "  The status filter is not a known report status.",
                "  status: Known statuses: new, triaged, confirmed, rejected, resolved.",
                AbuseFixtures.CorrectHint,
            ],
            cli.StderrLines);
    }
}
