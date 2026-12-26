using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands.Abuse;

public sealed class AbuseQueueCommandTests
{
    private const string QueueRefusal =
        "✗ This API key may not read the abuse queue of the server: that needs an owner key with the tenants:write scope in the workspace "
        + "that operates this Kyberware server.";

    private const string QueueHint = "  `kyberware abuse reports` lists the reports against your own links. `kyberware whoami` shows the key in use.";

    [Fact]
    public async Task The_queue_names_each_workspace_by_slug_and_each_report_by_its_tail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A("new"), AbuseFixtures.B());
        AbuseFixtures.AnswerWorkspaces(cli);

        int exit = await cli.RunAsync("abuse", "queue");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
        Assert.Equal(["include_deleted=true&limit=200"], AbuseFixtures.Queries(cli, AbuseFixtures.TenantsPath));
        Assert.Equal(4, cli.Requests.Count);
        string[] lines = cli.StdoutLines;
        Assert.Equal(4, lines.Length);
        Assert.Equal(["ID", "Received", "Workspace", "Link", "Reason", "Status", "Details"], AbuseFixtures.Cells(lines[0]));
        Assert.Equal(
            ["3a2c1d57", "2026-11-30 10:00", "acme", AbuseFixtures.LinkId, "phishing", "new", AbuseFixtures.ExcerptA],
            AbuseFixtures.Cells(lines[1]));
        Assert.Equal(
            ["7f4b8a06", "2026-11-30 10:00", "acme", AbuseFixtures.LinkId, "phishing", "new", AbuseFixtures.DetailsB],
            AbuseFixtures.Cells(lines[2]));
        Assert.Equal(
            "· 2 reports · decide: kyberware abuse decide 3a2c1d57 --decision <decision> --note <text> · full texts: --output yaml · for scripts: --json",
            lines[3]);
        Assert.Empty(cli.StderrLines);
        AbuseFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task One_report_has_a_singular_footer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.C());
        AbuseFixtures.AnswerWorkspaces(cli);

        int exit = await cli.RunAsync("abuse", "queue");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "· 1 report · decide: kyberware abuse decide 5e0b9c21 --decision <decision> --note <text> · full texts: --output yaml · for scripts: --json",
            cli.StdoutLines[^1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Without_the_workspace_list_the_workspaces_show_their_short_ids(HttpStatusCode status)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            AbuseFixtures.B(),
            AbuseFixtures.Report(AbuseFixtures.TriagedId, "triaged", tenantId: AbuseFixtures.DefaultWorkspaceId));
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.TenantsPath, _ => AbuseFixtures.Status(status));

        int exit = await cli.RunAsync("abuse", "queue", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal("7e8f9012", AbuseFixtures.Cells(lines[1])[2]);
        Assert.Equal(AbuseFixtures.AcmeShort, AbuseFixtures.Cells(lines[2])[2]);
        Assert.Contains(
            cli.StderrLines,
            line => line.StartsWith("Could not read the workspace list (HTTP ", StringComparison.Ordinal)
                && line.EndsWith("), so workspaces are shown by their short ids.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--output", "yaml")]
    [InlineData("--output", "csv")]
    public async Task Machine_formats_read_no_workspace_list(params string[] format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.B());
        AbuseFixtures.AnswerWorkspaces(cli);

        int exit = await cli.RunAsync(["abuse", "queue", .. format]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AbuseFixtures.TenantsPath));
    }

    [Theory]
    [InlineData("· The abuse queue has no open reports.")]
    [InlineData("· The abuse queue has no new reports.", "--status", "new")]
    [InlineData("· There are no abuse reports on this server.", "--all")]
    public async Task An_empty_queue_reads_no_workspace_list(string message, params string[] options)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath);
        AbuseFixtures.AnswerWorkspaces(cli);

        int exit = await cli.RunAsync(["abuse", "queue", .. options]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([message], cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AbuseFixtures.TenantsPath));
    }

    [Fact]
    public async Task All_reads_five_statuses_on_the_admin_path_and_json_carries_the_workspace_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A());

        int exit = await cli.RunAsync("abuse", "queue", "--all", "--limit", "50", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["status=new&limit=50", "status=triaged&limit=50", "status=confirmed&limit=50", "status=rejected&limit=50", "status=resolved&limit=50"],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
        JsonArray reports = Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout));
        Assert.Equal(AbuseFixtures.AcmeId, (string?)reports[0]!["tenant_id"]);
    }

    [Fact]
    public async Task Csv_carries_the_workspace_id_and_safe_texts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            AbuseFixtures.Report(AbuseFixtures.ReportB, details: "@cmd", createdAt: "2026-11-30T10:00:52+00:00"));

        int exit = await cli.RunAsync("abuse", "queue", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "id,workspace_id,link_id,reason,status,created_at,resolved_at,has_reporter_contact,details,resolution_note\r\n"
                + AbuseFixtures.ReportB + "," + AbuseFixtures.AcmeId + "," + AbuseFixtures.LinkId
                + ",phishing,new,2026-11-30T10:00:52.0000000+00:00,,false,'@cmd,\r\n",
            cli.Stdout);
        Assert.DoesNotContain(",workspace,", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rate_limited_status_read_is_retried()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        int reads = 0;
        cli.AnswerWith(
            HttpMethod.Get,
            AbuseFixtures.QueuePath,
            _ => Interlocked.Increment(ref reads) == 1 ? AbuseFixtures.RateLimited() : CliHarness.JsonResponse(HttpStatusCode.OK, AbuseFixtures.Page()));

        int exit = await cli.RunAsync("abuse", "queue", "--status", "new");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, AbuseFixtures.QueuePath).Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays.ToArray());
    }

    [Fact]
    public async Task A_workspace_owner_is_told_about_abuse_reports()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "queue");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([QueueRefusal, QueueHint], cli.StderrLines);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_token_session_keeps_the_alternative_before_its_hint()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access => ("This sign-in may not " + access.Action + ".", "Only the instance operator may."),
            forTokenStatus: null);

        int exit = await cli.RunAsync("abuse", "queue");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                "✗ This sign-in may not read the abuse queue of the server.",
                "  `kyberware abuse reports` lists the reports against your own links. Only the instance operator may.",
            ],
            cli.StderrLines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
    }

    [Fact]
    public async Task A_400_shows_the_servers_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.UnknownStatus());

        int exit = await cli.RunAsync("abuse", "queue", "--status", "triaged");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(AbuseFixtures.ValidationFailedSentence, cli.StderrLines[0]);
        Assert.Equal("  The status filter is not a known report status.", cli.StderrLines[1]);
    }

    [Fact]
    public async Task Usage_errors_need_no_profile()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("abuse", "queue", "--status", "closed");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ \"closed\" is not a known status. Use one of: new, triaged, confirmed, rejected, resolved."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }
}
