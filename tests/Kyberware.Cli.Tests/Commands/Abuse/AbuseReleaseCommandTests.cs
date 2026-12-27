using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Abuse;

public sealed class AbuseReleaseCommandTests
{
    private const string Reason = "The workspace removed the page; appeal accepted.";

    private const string Again = "It answers visitors again.";

    private const string Done = "✓ Link 7319422148110589953 is out of quarantine.";

    private const string Refusal =
        "✗ This API key may not release links from quarantine: that needs an owner key with the tenants:write scope in the workspace "
        + "that operates this Kyberware server.";

    [Fact]
    public async Task The_question_names_the_workspace_and_the_open_reports_of_the_link()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A(), AbuseFixtures.B(), AbuseFixtures.C());
        AbuseFixtures.AnswerWorkspaces(cli);
        cli.Answer(HttpMethod.Post, AbuseFixtures.ReleasePath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Release link 7319422148110589953 of workspace acme (2 open reports: phishing) from quarantine? " + Again],
            cli.Prompt.Questions.ToArray());
        Assert.Equal(
            ["status=new&limit=200", "status=triaged&limit=200", "status=confirmed&limit=200"],
            AbuseFixtures.Queries(cli, AbuseFixtures.QueuePath));
        Assert.Equal(["include_deleted=true&limit=200"], AbuseFixtures.Queries(cli, AbuseFixtures.TenantsPath));
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, AbuseFixtures.ReleasePath));
        AbuseFixtures.AssertBody("""{"reason":"The workspace removed the page; appeal accepted."}""", post);
        AbuseFixtures.AssertFreshKey(post);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, AbuseFixtures.QuarantinePath));
        Assert.Equal([Done], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task One_report_and_reports_that_were_not_read_are_worded_as_for_the_quarantine()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal)
            {
                ["new"] = AbuseFixtures.Many("new", seed: 1, count: 10_001),
                ["confirmed"] = [AbuseFixtures.A()],
            });
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.TenantsPath, _ => AbuseFixtures.Status(HttpStatusCode.InternalServerError));
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Release link 7319422148110589953 of workspace 567890ab (at least 1 open report: phishing) from quarantine? " + Again],
            cli.Prompt.Questions.ToArray());
    }

    [Fact]
    public async Task Without_a_matching_report_the_question_says_that_none_names_the_link()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.C());
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["Release link 7319422148110589953 from quarantine? " + Again + " No open abuse report names this link."],
            cli.Prompt.Questions.ToArray());
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AbuseFixtures.TenantsPath));
    }

    [Fact]
    public async Task Without_a_match_while_reports_were_not_read_the_question_stays_plain()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.QueuePath,
            new Dictionary<string, JsonObject[]>(StringComparer.Ordinal) { ["triaged"] = AbuseFixtures.Many("triaged", seed: 2, count: 10_001) });
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["Release link 7319422148110589953 from quarantine? " + Again], cli.Prompt.Questions.ToArray());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task An_unreadable_queue_leaves_the_plain_question(HttpStatusCode status)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(status));
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason, "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["Release link 7319422148110589953 from quarantine? " + Again], cli.Prompt.Questions.ToArray());
        Assert.Contains(
            "Could not read the abuse queue (HTTP " + ((int)status).ToString(CultureInfo.InvariantCulture)
                + "), so the question does not name the workspace.",
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AbuseFixtures.TenantsPath));
    }

    [Fact]
    public async Task A_refused_queue_ends_the_command_before_the_question()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.QueuePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([Refusal, AbuseFixtures.WhoamiHint], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        AbuseFixtures.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Yes_reads_nothing_and_releases_at_once()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Post, AbuseFixtures.ReleasePath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason, "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Equal(HttpMethod.Post, Assert.Single(cli.Requests).Method);
        Assert.Equal(
            "{\"link_id\":\"7319422148110589953\",\"reason\":\"" + Reason + "\",\"released\":true}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal([Done], cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required_and_nothing_is_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Releasing link 7319422148110589953 from quarantine needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to release it without asking.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task No_keeps_the_link_quarantined_and_reports_it_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AbuseFixtures.AssertOnlyReads(cli);
        Assert.Equal(
            "{\"link_id\":\"7319422148110589953\",\"reason\":\"" + Reason + "\",\"released\":false}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· Link 7319422148110589953 stays quarantined."], cli.StderrLines);
    }

    [Fact]
    public async Task Ctrl_C_at_the_question_cancels()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath);
        cli.InterruptAtNextQuestion();

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["✗ The command was cancelled."], cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, AbuseFixtures.ReleasePath));
    }

    [Fact]
    public async Task An_unknown_link_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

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
            AbuseFixtures.ReleasePath,
            _ => AbuseFixtures.Invalid(
                "Lifting a quarantine has to carry a reason.",
                "reason",
                "Say why the withdrawal is being lifted. The appeal is part of the record."));

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                AbuseFixtures.ValidationFailedSentence,
                "  Lifting a quarantine has to carry a reason.",
                "  reason: Say why the withdrawal is being lifted. The appeal is part of the record.",
                AbuseFixtures.CorrectHint,
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_release_is_the_operator_refusal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Post, AbuseFixtures.ReleasePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([Refusal, AbuseFixtures.WhoamiHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_token_session_gets_the_refusal_worded_for_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerWith(HttpMethod.Post, AbuseFixtures.ReleasePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access => ("This sign-in may not " + access.Action + ".", "Only the instance operator may."),
            forTokenStatus: null);

        int exit = await cli.RunAsync("abuse", "release", AbuseFixtures.LinkId, "--reason", Reason, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(["✗ This sign-in may not release links from quarantine.", "  Only the instance operator may."], cli.StderrLines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
    }

    [Theory]
    [InlineData("✗ \"1.5\" is not a link id. A link id is a number such as 7319422148110589953.", "1.5", "--reason", Reason)]
    [InlineData("✗ Give the reason with --reason: why the quarantine is lifted.", AbuseFixtures.LinkId)]
    public async Task Usage_errors_need_no_profile(string message, params string[] arguments)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["abuse", "release", .. arguments]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.False(cli.ConfigExists);
    }
}
