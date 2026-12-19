using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Abuse;

public sealed class AbuseDecideCommandTests
{
    private const string Note = "The page imitates a bank login.";

    private const string QuarantineInfo =
        "· Deciding does not withdraw the link. Quarantine it with `kyberware abuse quarantine 7319422148110589953 --reason <text>`.";

    private const string DecideRefusal =
        "✗ This API key may not decide abuse reports: that needs an owner key with the tenants:write scope in the workspace "
        + "that operates this Kyberware server.";

    private static readonly string PathA = AbuseFixtures.DecisionPath(AbuseFixtures.ReportA);

    private static readonly string PathB = AbuseFixtures.DecisionPath(AbuseFixtures.ReportB);

    [Fact]
    public async Task A_whole_id_is_decided_with_one_post_and_no_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Post, PathA, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", " Confirmed ", "--note", "  " + Note + "  ");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(PathA, post.Uri.AbsolutePath);
        AbuseFixtures.AssertBody("""{"status":"confirmed","resolution_note":"The page imitates a bank login."}""", post);
        AbuseFixtures.AssertFreshKey(post);
        Assert.Equal(
            [
                "✓ Report 3a2c1d57 is now confirmed.",
                "· Deciding does not withdraw the link. Quarantine it with `kyberware abuse quarantine <link-id> --reason <text>`.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_short_form_is_looked_up_and_the_whole_id_is_decided()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A(), AbuseFixtures.B());
        cli.Answer(HttpMethod.Post, PathB, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortB, "--decision", "confirmed", "--note", Note);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(3, cli.RequestsTo(HttpMethod.Get, AbuseFixtures.QueuePath).Count);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, PathB));
        AbuseFixtures.AssertFreshKey(post);
        Assert.Equal(["✓ Report 7f4b8a06 is now confirmed (it was new).", QuarantineInfo], cli.StdoutLines);
    }

    [Fact]
    public async Task The_same_status_with_another_note_stays()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A(note: "Looks like phishing."));
        cli.Answer(HttpMethod.Post, PathA, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortA, "--decision", "confirmed", "--note", Note);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, PathA));
        Assert.Equal(["✓ Report 3a2c1d57 stays confirmed, with the new note.", QuarantineInfo], cli.StdoutLines);
    }

    [Fact]
    public async Task The_same_status_and_note_send_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A(note: " " + Note + " "));

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortA, "--decision", "confirmed", "--note", Note, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AbuseFixtures.AssertOnlyReads(cli);
        Assert.Equal(
            JsonNode.Parse(
                "{\"id\":\"" + AbuseFixtures.ReportA + "\",\"status\":\"confirmed\",\"resolution_note\":\"" + Note
                    + "\",\"link_id\":\"" + AbuseFixtures.LinkId + "\",\"previous_status\":\"confirmed\",\"recorded\":false}")!.ToJsonString(),
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· Report 3a2c1d57 is already confirmed with this note, so nothing was sent."], cli.StderrLines);
    }

    [Fact]
    public async Task A_rejection_names_the_release_with_the_reports_link()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.C());
        cli.Answer(HttpMethod.Post, AbuseFixtures.DecisionPath(AbuseFixtures.ReportC), HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortC, "--decision", "rejected", "--note", "The page is the shop's own sale page.");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Report 5e0b9c21 is now rejected (it was new).",
                "· If the link was quarantined for this report, release it with `kyberware abuse release " + AbuseFixtures.OtherLinkId
                    + " --reason <text>`.",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_rejection_by_whole_id_names_the_release_with_a_placeholder_and_triaged_names_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Post, PathA, HttpStatusCode.NoContent, string.Empty);

        int rejected = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "rejected", "--note", Note);
        string[] rejectedLines = cli.StdoutLines;
        cli.ClearOutput();
        int triaged = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "triaged", "--note", Note);

        Assert.Equal(ExitCodes.Success, rejected);
        Assert.Equal(
            [
                "✓ Report 3a2c1d57 is now rejected.",
                "· If the link was quarantined for this report, release it with `kyberware abuse release <link-id> --reason <text>`.",
            ],
            rejectedLines);
        Assert.Equal(ExitCodes.Success, triaged);
        Assert.Equal(["✓ Report 3a2c1d57 is now triaged."], cli.StdoutLines);
    }

    [Fact]
    public async Task An_unknown_report_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "confirmed", "--note", Note);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ There is no abuse report with the id " + AbuseFixtures.ReportA + ".",
                "  `kyberware abuse queue --all` lists the reports; add --json to see their whole ids.",
            ],
            cli.StderrLines);
    }

    [Theory]
    [InlineData("The decision does not name a status an operator may set.", "status", "Allowed: triaged, confirmed, rejected, resolved.")]
    [InlineData(
        "A decision has to carry a statement of reasons.",
        "resolution_note",
        "Say what was decided and why. This is the record the notice is answered from.")]
    [InlineData("The statement of reasons is too long.", "resolution_note", "A resolution note must be at most 4000 characters.")]
    public async Task A_refused_decision_shows_the_servers_detail(string detail, string field, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Post, PathA, _ => AbuseFixtures.Invalid(detail, field, message));

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "confirmed", "--note", Note);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [AbuseFixtures.ValidationFailedSentence, "  " + detail, "  " + field + ": " + message, AbuseFixtures.CorrectHint],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_lookup_is_the_decide_refusal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortA, "--decision", "confirmed", "--note", Note);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([DecideRefusal, AbuseFixtures.WhoamiHint], cli.StderrLines);
        AbuseFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_refused_decision_is_the_decide_refusal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Post, PathA, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "confirmed", "--note", Note, "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(DecideRefusal, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(cli.StderrLines, line => line.StartsWith("  The server answered POST " + PathA + " with HTTP 403", StringComparison.Ordinal));
        Assert.Contains(AbuseFixtures.WhoamiHint, cli.StderrLines);
    }

    [Fact]
    public async Task A_token_session_gets_the_decide_refusal_worded_for_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerWith(HttpMethod.Post, PathA, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access => ("This sign-in may not " + access.Action + ".", "Only the instance operator may."),
            forTokenStatus: null);

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "confirmed", "--note", Note);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(["✗ This sign-in may not decide abuse reports.", "  Only the instance operator may."], cli.StderrLines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
    }

    [Fact]
    public async Task A_503_is_not_retried_without_server_idempotency()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Post,
            PathA,
            () => AbuseFixtures.Status(HttpStatusCode.ServiceUnavailable),
            () => CliHarness.JsonResponse(HttpStatusCode.NoContent, string.Empty));

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "resolved", "--note", Note);

        Assert.Equal(ExitCodes.ServerError, exit);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, PathA);
        Assert.Single(posts);
        Assert.False(string.IsNullOrEmpty(posts[0].Headers["Idempotency-Key"]));
    }

    [Fact]
    public async Task Csv_has_fixed_columns_with_the_absent_ones_empty()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Post, PathA, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ReportA, "--decision", "confirmed", "--note", "=cmd", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "id,status,resolution_note,link_id,previous_status,recorded\r\n" + AbuseFixtures.ReportA + ",confirmed,'=cmd,,,true\r\n",
            cli.Stdout);
        Assert.Equal("✓ Report 3a2c1d57 is now confirmed.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task Json_carries_the_previous_status_and_link_when_the_report_was_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.B());
        cli.Answer(HttpMethod.Post, PathB, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortB, "--decision", "triaged", "--note", Note, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject result = Assert.IsType<JsonObject>(JsonNode.Parse(cli.Stdout));
        Assert.Equal("triaged", (string?)result["status"]);
        Assert.Equal("new", (string?)result["previous_status"]);
        Assert.Equal(AbuseFixtures.LinkId, (string?)result["link_id"]);
        Assert.True((bool)result["recorded"]!);
    }

    [Theory]
    [InlineData("✗ Name the abuse report by its id or at least the last 8 characters of it.", "3a2c1d5", "--decision", "confirmed", "--note", "x")]
    [InlineData("✗ Name the abuse report by its id or at least the last 8 characters of it.", "autumn", "--decision", "confirmed", "--note", "x")]
    [InlineData("✗ Choose the decision with --decision triaged, confirmed, rejected or resolved.", "3a2c1d57", "--note", "x")]
    [InlineData("✗ A report cannot be set back to new. Use triaged, confirmed, rejected or resolved.", "3a2c1d57", "--decision", "NEW", "--note", "x")]
    [InlineData("✗ \"done\" is not a decision. Use triaged, confirmed, rejected or resolved.", "3a2c1d57", "--decision", "done", "--note", "x")]
    [InlineData("✗ Give the reasons with --note: what was decided and why.", "3a2c1d57", "--decision", "confirmed")]
    [InlineData("✗ Give the reasons with --note: what was decided and why.", "3a2c1d57", "--decision", "confirmed", "--note", "   ")]
    public async Task Usage_errors_need_no_profile(string message, params string[] arguments)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["abuse", "decide", .. arguments]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task Neither_option_shows_an_example_with_the_reference()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("abuse", "decide", " 9e42-6b0f3a2c1d57 ");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Record the decision with --decision and its reasons with --note.",
                "  For example `kyberware abuse decide 9e42-6b0f3a2c1d57 --decision confirmed --note \"The page imitates a bank login.\"`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_note_that_is_too_long_or_holds_a_key_is_refused_before_the_profile()
    {
        using CliHarness cli = new();

        int tooLong = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortA, "--decision", "confirmed", "--note", new string('n', 4001));
        string[] tooLongLines = cli.StderrLines;
        cli.ClearOutput();
        int withKey = await cli.RunAsync("abuse", "decide", AbuseFixtures.ShortA, "--decision", "confirmed", "--note", "key " + CliHarness.ApiKey);

        Assert.Equal(ExitCodes.Usage, tooLong);
        Assert.Equal(["✗ --note may have at most 4000 characters; this one has 4,001."], tooLongLines);
        Assert.Equal(ExitCodes.Usage, withKey);
        Assert.Equal(
            [
                "✗ The note contains something that looks like a Kyberware key, so it was not sent.",
                "  Remove the key from it. If it is a real key, it is now in your shell history: revoke it if it still works.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
        cli.AssertNoSecretLeaked();
    }
}
