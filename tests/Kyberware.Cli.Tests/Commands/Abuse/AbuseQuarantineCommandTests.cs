using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Abuse;

public sealed class AbuseQuarantineCommandTests
{
    private const string Reason = "Phishing page, report 3a2c1d57.";

    private const string Gone = "It answers 410 Gone to every visitor until it is released.";

    private const string Done = "✓ Link 7319422148110589953 is quarantined: it answers 410 Gone until it is released.";

    private const string ReleaseInfo = "· Release it with `kyberware abuse release 7319422148110589953 --reason <text>`.";

    private const string Refusal =
        "✗ This API key may not quarantine links: that needs an owner key with the tenants:write scope in the workspace "
        + "that operates this Kyberware server.";

    [Fact]
    public async Task The_question_names_the_workspace_and_the_open_reports_of_the_link()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A(), AbuseFixtures.B(), AbuseFixtures.C());
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.Answer(HttpMethod.Post, AbuseFixtures.QuarantinePath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", "  " + Reason + " ");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Quarantine link 7319422148110589953 of workspace acme (2 open reports: phishing)? " + Gone],
            cli.Prompt.Questions.ToArray());
        Assert.Equal(
            ["status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
        Assert.Equal(["include_deleted=true&limit=200"], AbuseFixtures.Queries(cli, AbuseFixtures.TenantsPath));
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, AbuseFixtures.QuarantinePath));
        AbuseFixtures.AssertBody("""{"reason":"Phishing page, report 3a2c1d57."}""", post);
        AbuseFixtures.AssertFreshKey(post);
        Assert.Equal(cli.Requests[^1], post);
        Assert.Equal([Done, ReleaseInfo], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task One_report_is_one_open_report_and_reasons_follow_their_oldest_report()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.C());
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.Prompt.Confirmations.Enqueue(false);

        int one = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.OtherLinkId, "--reason", Reason);

        using CliHarness two = new() { Interactive = true };
        await two.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            two,
            AbuseFixtures.QueuePath,
            AbuseFixtures.B(),
            AbuseFixtures.Report(AbuseFixtures.TriagedId, "triaged", reason: "malware", createdAt: "2026-11-30T09:00:00+00:00"),
            AbuseFixtures.Report(AbuseFixtures.ConfirmedId, "confirmed", reason: "phishing", createdAt: "2026-11-30T09:30:00+00:00"));
        AbuseFixtures.AnswerWorkspaces(two);
        two.Prompt.Confirmations.Enqueue(false);

        int both = await two.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, one);
        Assert.Equal(["Quarantine link 7319422148110589954 of workspace acme (1 open report: spam)? " + Gone], cli.Prompt.Questions.ToArray());
        Assert.Equal(ExitCodes.Success, both);
        Assert.Equal(
            ["Quarantine link 7319422148110589953 of workspace acme (3 open reports: malware, phishing)? " + Gone],
            two.Prompt.Questions.ToArray());
    }

    [Fact]
    public async Task Without_the_workspace_list_the_question_names_the_short_id()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.B());
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.TenantsPath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Quarantine link 7319422148110589953 of workspace 567890ab (1 open report: phishing)? " + Gone],
            cli.Prompt.Questions.ToArray());
    }

    [Fact]
    public async Task A_status_with_more_reports_than_are_read_makes_the_count_at_least()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["new"] = AbuseFixtures.Many("new", seed: 1, count: 10_001),
                ["triaged"] = [AbuseFixtures.A("triaged"), AbuseFixtures.B("triaged")],
            });
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Quarantine link 7319422148110589953 of workspace acme (at least 2 open reports: phishing)? " + Gone],
            cli.Prompt.Questions.ToArray());
    }

    [Fact]
    public async Task Without_a_matching_report_the_question_says_that_none_names_the_link()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.C());
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Quarantine link 7319422148110589953? " + Gone + " No open abuse report names this link."],
            cli.Prompt.Questions.ToArray());
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AbuseFixtures.TenantsPath));
    }

    [Fact]
    public async Task A_report_behind_200_older_ones_is_counted()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["new"] = [.. AbuseFixtures.Many("new", seed: 1, count: 200), AbuseFixtures.B()],
            });
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Quarantine link 7319422148110589953 of workspace acme (1 open report: phishing)? " + Gone],
            cli.Prompt.Questions.ToArray());
    }

    [Fact]
    public async Task Without_a_match_while_reports_were_not_read_the_question_stays_plain()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal) { ["new"] = AbuseFixtures.Many("new", seed: 1, count: 10_001) });
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["Quarantine link 7319422148110589953? " + Gone], cli.Prompt.Questions.ToArray());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task An_unreadable_queue_leaves_the_plain_question(HttpStatusCode status)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            AbuseFixtures.QueuePath,
            _ => status == HttpStatusCode.BadRequest ? AbuseFixtures.UnknownStatus() : AbuseFixtures.Status(status));
        cli.Answer(HttpMethod.Post, AbuseFixtures.QuarantinePath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["Quarantine link 7319422148110589953? " + Gone], cli.Prompt.Questions.ToArray());
        Assert.Contains(
            "Could not read the abuse queue (HTTP " + ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "), so the question does not name the workspace.",
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AbuseFixtures.TenantsPath));
        Assert.Single(cli.RequestsTo(HttpMethod.Post, AbuseFixtures.QuarantinePath));
    }

    [Fact]
    public async Task A_refused_queue_ends_the_command_before_the_question()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([Refusal, AbuseFixtures.WhoamiHint], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        AbuseFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_401_on_the_queue_ends_the_command()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Unauthorized));

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(cli.Prompt.Questions);
        AbuseFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Yes_reads_nothing_and_quarantines_at_once()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Post, AbuseFixtures.QuarantinePath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        CapturedRequest post = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(
            "{\"link_id\":\"7319422148110589953\",\"reason\":\"" + Reason + "\",\"quarantined\":true}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal([Done, ReleaseInfo], cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required_and_nothing_is_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Quarantining link 7319422148110589953 needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to quarantine it without asking.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Without_a_terminal_yes_quarantines_without_reading()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Post, AbuseFixtures.QuarantinePath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--yes", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.Requests);
        Assert.Equal(["link_id,reason,quarantined", "7319422148110589953,\"" + Reason + "\",true"], cli.StdoutLines);
    }

    [Fact]
    public async Task No_keeps_the_link_and_reports_it_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.B());
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, AbuseFixtures.QuarantinePath));
        AbuseFixtures.AssertOnlyReads(cli);
        Assert.Equal(
            "{\"link_id\":\"7319422148110589953\",\"reason\":\"" + Reason + "\",\"quarantined\":false}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· Link 7319422148110589953 was not quarantined."], cli.StderrLines);
    }

    [Fact]
    public async Task No_in_a_table_is_one_line()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Link 7319422148110589953 was not quarantined."], cli.StdoutLines);
    }

    [Fact]
    public async Task Ctrl_C_at_the_question_cancels()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.B());
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.InterruptAtNextQuestion();

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["✗ The command was cancelled."], cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, AbuseFixtures.QuarantinePath));
    }

    [Fact]
    public async Task An_unknown_link_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ There is no link with the id 7319422148110589953 on this server.", "  `kyberware abuse queue` shows the link id of each report."],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_reason_shows_the_servers_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Post,
            AbuseFixtures.QuarantinePath,
            _ => AbuseFixtures.Invalid(
                "A quarantine decision has to carry a reason.",
                "reason",
                "Say why the link is being withdrawn. It is served with the 410 trail."));

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                AbuseFixtures.ValidationFailedSentence,
                "  A quarantine decision has to carry a reason.",
                "  reason: Say why the link is being withdrawn. It is served with the 410 trail.",
                AbuseFixtures.CorrectHint,
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_quarantine_is_the_operator_refusal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Post, AbuseFixtures.QuarantinePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([Refusal, AbuseFixtures.WhoamiHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_token_session_gets_the_refusal_worded_for_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerWith(HttpMethod.Post, AbuseFixtures.QuarantinePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access => ("This sign-in may not " + access.Action + ".", "Only the instance operator may."),
            forTokenStatus: null);

        int exit = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(["✗ This sign-in may not quarantine links.", "  Only the instance operator may."], cli.StderrLines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
    }

    [Fact]
    public async Task The_canonical_id_is_sent_matched_and_shown()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.Report(linkId: "7"));
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.Answer(HttpMethod.Post, "/api/v1/admin/links/7/quarantine", HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("abuse", "quarantine", " 007 ", "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["Quarantine link 7 of workspace acme (1 open report: phishing)? " + Gone], cli.Prompt.Questions.ToArray());
        Assert.Single(cli.RequestsTo(HttpMethod.Post, "/api/v1/admin/links/7/quarantine"));
        Assert.Equal(
            ["✓ Link 7 is quarantined: it answers 410 Gone until it is released.", "· Release it with `kyberware abuse release 7 --reason <text>`."],
            cli.StdoutLines);
    }

    [Theory]
    [InlineData("✗ \"autumn\" is not a link id. A link id is a number such as 7319422148110589953.", "autumn", "--reason", Reason)]
    [InlineData("✗ \"0\" is not a link id. A link id is a number such as 7319422148110589953.", "0", "--reason", Reason)]
    [InlineData("✗ Give the reason with --reason: why the link is withdrawn.", AbuseFixtures.LinkId)]
    [InlineData("✗ Give the reason with --reason: why the link is withdrawn.", AbuseFixtures.LinkId, "--reason", " ")]
    public async Task Usage_errors_need_no_profile(string message, params string[] arguments)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["abuse", "quarantine", .. arguments]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_link_id_that_is_no_number_points_to_the_queue()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("abuse", "quarantine", "go.example.com/autumn", "--reason", Reason);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            "  `kyberware abuse queue` shows the link id of each report, and `kyberware links get <link>` the id of a link of your own workspace.",
            cli.StderrLines[1]);
    }

    [Fact]
    public async Task A_reason_that_is_too_long_or_holds_a_key_is_refused()
    {
        using CliHarness cli = new();

        int tooLong = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", new string('r', 1001));
        string[] tooLongLines = cli.StderrLines;
        cli.ClearOutput();
        int withKey = await cli.RunAsync("abuse", "quarantine", AbuseFixtures.LinkId, "--reason", CliHarness.ApiKey);

        Assert.Equal(ExitCodes.Usage, tooLong);
        Assert.Equal(["✗ --reason may have at most 1000 characters; this one has 1,001."], tooLongLines);
        Assert.Equal(ExitCodes.Usage, withKey);
        Assert.Equal("✗ The reason contains something that looks like a Kyberware key, so it was not sent.", cli.StderrLines[0]);
        cli.AssertNoSecretLeaked();
    }
}
