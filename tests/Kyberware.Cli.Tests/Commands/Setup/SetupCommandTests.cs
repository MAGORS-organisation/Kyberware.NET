using System.Net;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Setup.SetupWorkspace;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary>
/// <c>kyberware setup</c> as a whole: the checks before anything else, a workspace that is set up, the
/// reads that stop it, Ctrl+C and a refused key.
/// </summary>
public sealed class SetupCommandTests
{
    private const string NoTerminalMessage = "✗ `kyberware setup` asks questions, and there is no terminal to ask in.";

    private const string NoTerminalHint =
        "Run the steps as commands instead: `kyberware domains add <host>`, `kyberware domains verify <host>`, "
        + "`kyberware apps add ios <bundle-id> --team-id <team-id>` or `kyberware apps add android <package-name> --fingerprint <sha256>`, "
        + "`kyberware links create <url>`. `kyberware status` shows what is left.";

    private const string MachineFormatMessage =
        "✗ `kyberware setup` has no machine-readable output; it asks questions and prints its progress for people.";

    private const string MachineFormatHint = "  For a machine-readable overview use `kyberware status --json`.";

    private const string ChangeDomainsMessage =
        "✗ This API key may not change or check domains: that needs an admin or owner key with the domains:read and domains:write scopes.";

    private const string ChangeAppsMessage =
        "✗ This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and apps:write scopes.";

    private const string WaitLine =
        "· Checking for the TXT record of go.example.com every 30 seconds for up to 10 minutes. Press Ctrl+C to stop.";

    // ---------------------------------------------------------------------------------------------
    // Checks before the profile and any request
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_a_terminal_setup_exits_2_before_the_profile_is_resolved()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("setup");

        // Not signed in at all: resolving the profile would have exited 4.
        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Prompt.Questions);
        string[] lines = cli.StderrLines;
        Assert.Equal(NoTerminalMessage, lines[0]);
        Assert.Equal(NoTerminalHint, Flat(lines[1..]));
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task Without_a_terminal_setup_exits_2_also_when_signed_in_and_with_a_machine_format()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();

        int exit = await cli.RunAsync("setup", "--json", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.Stdout);
        Assert.Equal(NoTerminalMessage, cli.StderrLines[0]);
    }

    [Theory]
    [InlineData("--json", null)]
    [InlineData("--output", "json")]
    [InlineData("--output", "yaml")]
    [InlineData("--output", "csv")]
    public async Task A_machine_format_exits_2_before_any_request(string option, string? value)
    {
        using CliHarness cli = new() { Interactive = true };

        int exit = await cli.RunAsync(value is null ? ["setup", option] : ["setup", option, value]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Equal([MachineFormatMessage, MachineFormatHint], cli.StderrLines);
    }

    // ---------------------------------------------------------------------------------------------
    // A workspace that is set up
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_set_up_workspace_prints_the_done_lines_and_the_checklist_without_a_question_or_write()
    {
        using SetupWorkspace workspace = await StartDoneAsync();

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                .. Intro,
                DomainDone,
                DnsDone,
                AppDone,
                LinkDone,
                SdkKeyDone,
                string.Empty,
                "Setup  5 of 5 done",
                "  ✓ Domain       go.example.com, default",
                "  ✓ DNS check    https://go.example.com answers · checked 2026-11-30 09:00",
                "  ✓ App          iOS · com.example.shop",
                "  ✓ First link   go.example.com/autumn",
                "  ✓ SDK key      SdKy1234 for iOS · com.example.shop",
                StatusLine,
            ],
            workspace.Cli.StdoutLines);
        Assert.Empty(workspace.Cli.Stderr);
        Assert.Empty(workspace.Questions);
        string[] reads =
        [
            "GET /api/v1/tenants/me",
            "GET /api/v1/domains?limit=200",
            "GET /api/v1/apps?limit=200",
            "GET /api/v1/links?include_quarantined=true&limit=2",
            "GET " + WorkspaceFixtures.SdkKeysPath() + "?limit=200",
        ];
        Assert.Equal([.. reads, .. reads], workspace.RequestLines());
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_workspace_the_key_may_not_see_is_named_so_in_the_heading()
    {
        using SetupWorkspace workspace = await StartDoneAsync();
        workspace.Cli.AnswerWith(HttpMethod.Get, WorkspaceFixtures.TenantPath, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Kyberware setup  · go.example.test · workspace not visible to this key", workspace.Cli.StdoutLines[0]);
        Assert.Contains("Setup  5 of 5 done", workspace.Cli.StdoutLines);
    }

    // ---------------------------------------------------------------------------------------------
    // Reads that stop setup
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(WorkspaceFixtures.DomainsPath, "✗ This API key may not read domains: that needs a key with the domains:read scope.")]
    [InlineData(WorkspaceFixtures.AppsPath, "✗ This API key may not read apps: that needs a key with the apps:read scope.")]
    [InlineData(WorkspaceFixtures.LinksPath, "✗ This API key may not read links: that needs a key with the links:read scope.")]
    public async Task A_list_the_key_may_not_read_stops_with_exit_4_before_the_heading(string path, string message)
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Forbid(HttpMethod.Get, path);

        int exit = await workspace.RunAsync("--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(workspace.Cli.Stdout);
        Assert.Empty(workspace.Writes());
        Assert.Empty(workspace.Questions);
        string[] errors = workspace.Cli.StderrLines;
        int start = Array.IndexOf(errors, message);
        Assert.True(start >= 0, "The refusal is missing: " + string.Join(" | ", errors));
        Assert.Equal(
            "  The server answered GET " + path + " with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            errors[start + 1]);
        Assert.Equal(WhoamiHint, errors[start + 2]);
    }

    [Fact]
    public async Task A_list_that_fails_stops_setup_with_the_translated_error()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Cli.AnswerWith(
            HttpMethod.Get,
            WorkspaceFixtures.AppsPath,
            _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(workspace.Cli.Stdout);
        Assert.Empty(workspace.Writes());
        Assert.Equal("✗ The Kyberware server failed while handling the request.", workspace.Cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_dns_record_not_in_the_kyberware_form_stops_with_exit_1_without_a_check()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(WorkspaceFixtures.UntrustedDomainObject());

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal([.. Intro, DomainDone], workspace.Cli.StdoutLines);
        Assert.Equal(
            [
                "✗ The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown.",
                "  Do not publish DNS records the CLI did not show; check with `kyberware whoami` that this is your server.",
            ],
            workspace.Cli.StderrLines);
        Assert.Empty(workspace.Writes());
        Assert.Empty(workspace.Questions);
        Assert.DoesNotContain(WorkspaceFixtures.UntrustedTxtValue, workspace.Cli.Stdout, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------------------------------
    // Ctrl+C
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ctrl_C_at_the_first_question_stops_with_exit_130_and_the_setup_hint()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Cli.InterruptAtNextQuestion();

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal([DomainQuestion], workspace.Questions);
        Assert.Equal(Intro, workspace.Cli.StdoutLines);
        Assert.Equal([StoppedLine, StoppedHint], workspace.Cli.StderrLines);
        Assert.Empty(workspace.Writes());
    }

    [Fact]
    public async Task Ctrl_C_at_a_later_question_keeps_what_was_done()
    {
        using SetupWorkspace workspace = await StartAsync();
        using CancellationTokenSource stop = new();
        workspace.Cli.Cancellation = stop;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.DomainsPath, _ =>
        {
            workspace.Cli.Prompt.OnNextQuestion = stop.Cancel;
            return workspace.CreateDomain();
        });
        workspace.Answer("go.example.com");

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal([DomainQuestion, CheckHttpsQuestion], workspace.Questions);
        Assert.Equal([.. Intro, DomainAdded, PointAtEdge], workspace.Cli.StdoutLines);
        Assert.Equal([StoppedLine, StoppedHint], workspace.Cli.StderrLines);
        CapturedWrite(workspace, HttpMethod.Post, WorkspaceFixtures.DomainsPath);
        Assert.Single(workspace.Domains);
    }

    [Fact]
    public async Task Ctrl_C_during_the_ten_minute_wait_stops_with_exit_130()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(WorkspaceFixtures.PendingDomainObject());
        using CancellationTokenSource stop = new();
        workspace.Cli.Cancellation = stop;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath(), _ =>
        {
            HttpResponseMessage answer = workspace.CheckOwnership(WorkspaceFixtures.DomainId);
            if (workspace.OwnershipChecks == 3)
            {
                stop.Cancel();
            }

            return answer;
        });
        workspace.Confirm(true, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(3, workspace.OwnershipChecks);
        Assert.Equal([TimeSpan.FromSeconds(30)], workspace.Cli.Delays);
        Assert.Equal([CheckRecordQuestion, KeepCheckingQuestion], workspace.Questions);
        Assert.Equal([.. Intro, DomainDone, .. RecordLines, WaitLine], workspace.Cli.StdoutLines);
        Assert.Equal([StoppedLine, StoppedHint], workspace.Cli.StderrLines[^2..]);
        Assert.Empty(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyPath()));
    }

    // ---------------------------------------------------------------------------------------------
    // A refused write
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_refused_first_write_stops_with_exit_4()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Forbid(HttpMethod.Post, WorkspaceFixtures.DomainsPath);
        workspace.Answer("go.example.com");

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([DomainQuestion], workspace.Questions);
        Assert.Equal(Intro, workspace.Cli.StdoutLines);
        Assert.Equal([ChangeDomainsMessage, WhoamiHint], workspace.Cli.StderrLines);
        CapturedWrite(workspace, HttpMethod.Post, WorkspaceFixtures.DomainsPath);
        Assert.Empty(workspace.Domains);
    }

    [Fact]
    public async Task A_refused_later_write_stops_with_exit_4_and_keeps_the_earlier_writes()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Forbid(HttpMethod.Post, WorkspaceFixtures.AppsPath);
        workspace.Answer("go.example.com", "ios", WorkspaceFixtures.Bundle, WorkspaceFixtures.TeamId, string.Empty);
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync("--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Single(workspace.Domains);
        Assert.Empty(workspace.Apps);
        Assert.Equal(
            [HttpMethod.Post.Method + " " + WorkspaceFixtures.DomainsPath, HttpMethod.Post.Method + " " + WorkspaceFixtures.AppsPath],
            workspace.Writes().Select(request => request.Method.Method + " " + request.Uri.AbsolutePath));
        Assert.Contains(DomainAdded, workspace.Cli.StdoutLines);
        Assert.Equal(AddAppQuestion, workspace.Questions[2]);
        Assert.Equal(AppStoreIdQuestion, workspace.Questions[^1]);
        string[] errors = workspace.Cli.StderrLines;
        int start = Array.IndexOf(errors, ChangeAppsMessage);
        Assert.True(start >= 0, "The refusal is missing: " + string.Join(" | ", errors));
        Assert.Equal(
            "  The server answered POST /api/v1/apps with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            errors[start + 1]);
        Assert.Equal(WhoamiHint, errors[start + 2]);
        workspace.AssertKeys();
    }

    /// <summary>Fails unless exactly one write went to a method and path, and returns it.</summary>
    private static CapturedRequest CapturedWrite(SetupWorkspace workspace, HttpMethod method, string path)
    {
        CapturedRequest write = Assert.Single(workspace.Writes());
        Assert.Equal(method, write.Method);
        Assert.Equal(path, write.Uri.AbsolutePath);
        return write;
    }
}
