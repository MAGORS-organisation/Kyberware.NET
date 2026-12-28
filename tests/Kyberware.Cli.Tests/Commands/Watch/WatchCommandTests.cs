using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Tests.Commands.Status;
using Kyberware.Cli.Tests.Watch;

namespace Kyberware.Cli.Tests.Commands.Watch;

public sealed partial class WatchCommandTests
{
    private const string Esc = "\u001b";

    private const string EnterPanel = Esc + "[?1049h" + Esc + "[?25l" + Esc + "[2J";

    private const string LeavePanel = Esc + "[?25h" + Esc + "[?1049l";

    private const string LinksPath = "/api/v1/links";

    // ---------------------------------------------------------------------------------------------
    // Help and usage errors
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_command_has_the_description_and_the_options_of_the_spec_in_order()
    {
        using CliHarness cli = new();
        Command watch = cli.CreateContext().Parse.RootCommandResult.Command.Subcommands.Single(command => command.Name == "watch");

        Assert.Equal("Follow clicks, installs, webhook deliveries and abuse reports live until you press q.", watch.Description);
        Assert.Empty(watch.Subcommands);
        Assert.Empty(watch.Arguments);
        Assert.Equal(
            ["--last", "--interval", "--stop-after", "--link", "--domain", "--template", "--country", "--platform", "--include-bots"],
            watch.Options.Select(option => option.Name).ToArray());
        Assert.Equal("Length of the moving period the numbers count, from 1m to 24h. Default: 1m.", OptionOf(watch, "--last").Description);
        Assert.Equal("How often the server counts again, from 2s to 60s. Default: 5s.", OptionOf(watch, "--interval").Description);
        Assert.Equal(
            "Stop by itself after this long, from 10s to 30d. Default: run until you press q or Ctrl+C.",
            OptionOf(watch, "--stop-after").Description);
        Assert.Equal("Count only this link: its slug, short URL or id.", OptionOf(watch, "--link").Description);
        Assert.Equal(
            "Count only the clicks from this country, for example SK. This does not change the installs and the conversions.",
            OptionOf(watch, "--country").Description);
        Assert.Equal(
            "Count only this platform: ios, android, desktop, other, bot or unknown. The browser decides for the clicks, and the app for the installs and the conversions.",
            OptionOf(watch, "--platform").Description);
        Assert.Equal("Count the clicks of crawlers and bots too.", OptionOf(watch, "--include-bots").Description);
    }

    [Fact]
    public async Task Help_shows_the_value_names_in_order()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("watch", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        string[] labels =
        [
            "--last <duration>",
            "--interval <duration>",
            "--stop-after <duration>",
            "--link <link>",
            "--domain <host|id>",
            "--template <template>",
            "--country <code>",
            "--platform <platform>",
            "--include-bots",
        ];
        int[] positions = [.. labels.Select(label => cli.Stdout.IndexOf(label, StringComparison.Ordinal))];
        Assert.All(positions, position => Assert.True(position >= 0, "An option of watch is missing from the help."));
        Assert.Equal(positions.Order().ToArray(), positions);
        Assert.Contains("Follow clicks, installs, webhook deliveries and abuse reports live until you press q.", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<ios|", cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--interval", "5", "--interval needs a duration such as 5s or 30s.")]
    [InlineData("--interval", "1s", "--interval must be between 2 seconds and 1 minute.")]
    [InlineData("--interval", "61s", "--interval must be between 2 seconds and 1 minute.")]
    [InlineData("--last", "2d", "--last must be between 1 minute and 24 hours.")]
    [InlineData("--last", "30s", "--last must be between 1 minute and 24 hours.")]
    [InlineData("--last", "soon", "--last needs a duration such as 15m or 1h.")]
    [InlineData("--stop-after", "5s", "--stop-after must be between 10 seconds and 30 days.")]
    [InlineData("--stop-after", "31d", "--stop-after must be between 10 seconds and 30 days.")]
    [InlineData("--stop-after", "later", "--stop-after needs a duration such as 30m or 8h.")]
    public async Task A_duration_outside_its_option_is_a_usage_error_without_a_request(string option, string value, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("watch", option, value);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task The_durations_are_checked_in_the_order_last_interval_stop_after()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("watch", "--stop-after", "1s", "--interval", "1s", "--last", "1s");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --last must be between 1 minute and 24 hours.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_filter_usage_error_comes_before_the_profile()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("watch", "--country", "XYZ1");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ \"XYZ1\" is not a country code. Use an ISO code such as SK.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_extra_word_is_a_usage_error()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("watch", "now");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
    }

    // ---------------------------------------------------------------------------------------------
    // Terminals
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_panel_refuses_standard_output_that_is_not_a_terminal_without_reading_the_profile()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ `kyberware watch` draws a live panel, and standard output is not a terminal.",
                "  For a feed that scripts can read, run `kyberware watch --json`.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    [Fact]
    public async Task The_panel_refuses_standard_input_that_is_not_a_terminal()
    {
        using CliHarness cli = new() { Interactive = true, InputRedirected = true };
        cli.Variables["TERM"] = "xterm-256color";
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ `kyberware watch` draws a live panel, and standard input is not a terminal.",
                "  Run it with standard input from the terminal, or run `kyberware watch --json` for a feed that scripts can read.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    [Fact]
    public async Task A_dumb_terminal_cannot_draw_the_panel()
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Variables["TERM"] = "dumb";
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ This terminal cannot draw the live panel: it does not support cursor movement.",
                "  Use another terminal, or run `kyberware watch --json` for a feed of lines.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_terminal_without_term_cannot_draw_the_panel()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ This terminal cannot draw the live panel: TERM is not set, so the terminal type is not known.",
                "  Set TERM to the type of your terminal, for example xterm-256color, or run `kyberware watch --json` for a feed of lines.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Without_a_sign_in_the_command_ends_with_exit_4()
    {
        using CliHarness cli = Terminal();

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.StartsWith("✗ You are not signed in", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.Stdout);
    }

    // ---------------------------------------------------------------------------------------------
    // The panel
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_panel_draws_the_numbers_and_the_rows_and_gives_the_terminal_back()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Stderr);
        Assert.StartsWith(EnterPanel, cli.Stdout, StringComparison.Ordinal);
        Assert.EndsWith(LeavePanel, cli.Stdout, StringComparison.Ordinal);
        ScreenBuffer screen = ScreenBuffer.Play(cli.Stdout);
        Assert.Equal(1, screen.Frames);
        Assert.False(screen.LineFeeds);
        Assert.Equal(0, screen.StyleSequences);
        Assert.Equal(ExpectedPanel(WorkspaceTitle(), "Webhooks     ✓ 1 delivered  ! 0 retrying  ✗ 0 given up"), screen.Lines.ToArray());
        Assert.Equal(
            [
                "GET /api/v1/tenants/me",
                "GET /api/v1/analytics/stream",
                "GET /api/v1/webhooks",
                "GET /api/v1/webhooks/deliveries",
                "GET /api/v1/abuse-reports",
                "GET /api/v1/domains",
            ],
            cli.Requests.Select(request => request.Method.Method + " " + request.Uri.AbsolutePath).ToArray());
        Assert.Equal(
            ["from=2026-12-01T11:59:00Z", "interval_seconds=5"],
            WatchTestData.QueryPairs(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath)[0].Uri));
        Assert.Equal("text/event-stream", cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath)[0].Headers["Accept"]);
        StatusTestSupport.AssertReadsOnly(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        Assert.Equal(0, cli.Keys.Waiting);
    }

    [Fact]
    public async Task A_workspace_the_key_may_not_read_leaves_the_title_without_it()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Forbidden);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Success, exit);
        ScreenBuffer screen = ScreenBuffer.Play(cli.Stdout);
        Assert.Equal(Top("Kyberware CLI " + CliApplication.ProductVersion, "12:00:00"), screen.Lines[0]);
    }

    [Fact]
    public async Task A_refused_credential_for_the_workspace_ends_the_command_with_exit_4()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Unauthorized);

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    [Fact]
    public async Task A_clock_ahead_of_the_server_is_calibrated_and_the_panel_opens()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        DateTimeOffset serverNow = cli.Now - TimeSpan.FromMinutes(5);
        cli.AnswerSequence(
            HttpMethod.Get,
            WatchTestData.StreamPath,
            () => WatchTestData.WindowRefused(serverNow),
            () => CliHarness.EventStreamResponse(Events(), keepOpen: true, serverDate: serverNow));
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Success, exit);
        Uri[] streams = [.. cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath).Select(request => request.Uri)];
        Assert.Equal(2, streams.Length);
        Assert.Contains("from=2026-12-01T11:54:00Z", WatchTestData.QueryPairs(streams[1]));
        Assert.StartsWith(EnterPanel, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_link_filter_is_looked_up_sent_and_named_in_the_subtitle()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch", "--link", "autumn", "--last", "15m");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinksPath, cli.Requests[0].Uri.AbsolutePath);
        Assert.Equal(
            ["from=2026-12-01T11:45:00Z", "interval_seconds=5", "link_id=" + LinkFixtures.LinkId],
            WatchTestData.QueryPairs(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath)[0].Uri));
        ScreenBuffer screen = ScreenBuffer.Play(cli.Stdout);
        Assert.Equal(Line("Last 15 minutes · link go.example.com/autumn · bots excluded"), screen.Lines[1]);
    }

    [Fact]
    public async Task A_lookup_the_key_may_not_make_is_access_denied_for_links()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        cli.AnswerStatus(LinksPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("watch", "--link", "autumn");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal("✗ This API key may not read links: that needs a key with the links:read scope.", cli.StderrLines[0]);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    [Fact]
    public async Task Webhooks_an_api_key_may_not_read_show_the_status_text()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.WebhooksPath, HttpStatusCode.Forbidden);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Success, exit);
        ScreenBuffer screen = ScreenBuffer.Play(cli.Stdout);
        Assert.Contains(Line("Webhooks     · this key may not see them (needs an admin or owner key with keys:read)"), screen.Lines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DeliveriesPath));
    }

    [Fact]
    public async Task Webhooks_a_viewer_sign_in_may_not_read_show_the_role_text()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInWithTokensAsync(role: "viewer");
        AnswerWorkspace(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.WebhooksPath, HttpStatusCode.Forbidden);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Success, exit);
        ScreenBuffer screen = ScreenBuffer.Play(cli.Stdout);
        Assert.Contains(Line("Webhooks     · your role may not see them (needs the admin or owner role)"), screen.Lines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_renewal_note_while_the_panel_is_open_becomes_the_panel_notice()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInWithTokensAsync();
        FakeTokenSource tokens = cli.Tokens!;
        tokens.RenewalNotice = "Renewed the single sign-on session.";
        AnswerWorkspace(cli);
        cli.AnswerSequence(
            HttpMethod.Get,
            WorkspaceFixtures.WebhooksPath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.Unauthorized),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.Webhooks(WorkspaceFixtures.WebhookObject())));
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Stderr);
        ScreenBuffer screen = ScreenBuffer.Play(cli.Stdout);
        Assert.False(screen.LineFeeds);
        Assert.Equal(Line("· Renewed the single sign-on session."), screen.Lines[^2]);
        Assert.Equal(1, tokens.RenewCalls);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken, FakeTokenSource.RenewedAccessToken);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Verbose_lines_reach_standard_error_only_after_the_panel_closed()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        string? duringSession = null;
        cli.OnRequest(HttpMethod.Get, WorkspaceFixtures.AbuseReportsPath, () => duringSession = cli.Stderr);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.NotNull(duringSession);
        Assert.Contains("GET /api/v1/analytics/stream", duringSession, StringComparison.Ordinal);
        Assert.DoesNotContain("GET /api/v1/webhooks", duringSession, StringComparison.Ordinal);
        Assert.Contains(cli.StderrLines, line => line.StartsWith("GET /api/v1/webhooks?include_deleted=true&limit=200 →", StringComparison.Ordinal));
        Assert.Contains(cli.StderrLines, line => line.StartsWith("GET /api/v1/domains?limit=200 →", StringComparison.Ordinal));
        Assert.DoesNotContain("GET /api/v1", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_color_keeps_the_cursor_movement_without_any_style()
    {
        using CliHarness cli = Terminal();
        cli.NoColor = false;
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch", "--no-color");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotMatch(StyleSequence(), cli.Stdout);
        Assert.Contains(Esc + "[1;1H", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(Esc + "[?1049h", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Colors_on_draw_the_styles_of_the_panel()
    {
        using CliHarness cli = Terminal();
        cli.NoColor = false;
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Matches(StyleSequence(), cli.Stdout);
        Assert.Contains(Esc + "[36m▄▄" + Esc + "[0m", cli.Stdout, StringComparison.Ordinal);
        Assert.EndsWith(Esc + "[0m" + LeavePanel, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ctrl_c_ends_the_panel_with_130_after_the_terminal_was_given_back()
    {
        using CliHarness cli = Terminal();
        using CancellationTokenSource cancellation = new();
        cli.Cancellation = cancellation;
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.OnRequest(HttpMethod.Get, WorkspaceFixtures.AbuseReportsPath, cancellation.Cancel);

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["✗ The command was cancelled."], cli.StderrLines);
        Assert.StartsWith(EnterPanel, cli.Stdout, StringComparison.Ordinal);
        Assert.EndsWith(LeavePanel, cli.Stdout, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------------------------------
    // Start failures: each before the panel opens
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_refused_permission_is_access_denied_for_statistics()
    {
        using CliHarness cli = await FailingStartAsync(() => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                "✗ This API key may not read statistics: that needs a key with the analytics:read scope.",
                "  `kyberware whoami` shows the key in use.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_missing_stream_is_e1()
    {
        using CliHarness cli = await FailingStartAsync(() => WorkspaceFixtures.StatusResponse(HttpStatusCode.NotFound));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ This server has no live statistics stream.",
                "  Use `kyberware stats summary` for the numbers of a period, or update the Kyberware server.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_refused_window_without_a_date_is_e3_after_one_request()
    {
        using CliHarness cli = await FailingStartAsync(() => WatchTestData.WindowRefused());

        int exit = await cli.RunAsync("watch", "--last", "15m");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ This computer's clock is ahead of the server's by more than 15 minutes, so the server refused the window.",
                "  Set this computer's clock right, or give a longer --last.",
            ],
            cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task Another_refused_request_is_worded_by_the_translator_with_exit_5()
    {
        using CliHarness cli = await FailingStartAsync(() => WatchTestData.WindowRefused(field: "platform"));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.StartsWith("✗ ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("clock", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task Too_many_streams_are_e4()
    {
        using CliHarness cli = await FailingStartAsync(WatchTestData.TooManyStreams);

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ Too many live statistics streams are open for this workspace.",
                "  Close another `kyberware watch` or a dashboard with live numbers, then run the command again.",
            ],
            cli.StderrLines);
        Assert.DoesNotContain("tenant", cli.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_server_failure_is_worded_by_the_translator_with_exit_1()
    {
        using CliHarness cli = await FailingStartAsync(
            () => CliHarness.ProblemResponse(HttpStatusCode.ServiceUnavailable, "dependency-unavailable", retryAfter: TimeSpan.FromSeconds(5)));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.StartsWith("✗ ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task No_answer_ends_the_command_with_exit_1()
    {
        using CliHarness cli = await FailingStartAsync(() => throw new HttpRequestException("Connection refused."));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.StartsWith("✗ Cannot reach the Kyberware server", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_server_that_is_too_old_ends_the_command_with_exit_1()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerWith(HttpMethod.Get, WatchTestData.StreamPath, _ =>
        {
            cli.ServerNamesItsApi = false;
            return CliHarness.EventStreamResponse(Events(), keepOpen: true);
        });

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ This server is too old for this CLI client.",
                "  The server must have version 1.0.0-b1 or later. Update it first, or install the CLI client of the server's release.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    [Fact]
    public async Task An_answer_that_is_not_an_event_stream_is_e5()
    {
        using CliHarness cli = await FailingStartAsync(
            () => CliHarness.EventStreamResponse(Events(), mediaType: "text/html"));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The server answered the live statistics request with text/html, not with an event stream.",
                "  Check the server address: it is the public address of the Kyberware control API, for example https://go.example.com.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task An_unreadable_first_snapshot_is_e6()
    {
        using CliHarness cli = await FailingStartAsync(
            () => CliHarness.EventStreamResponse([(AnalyticsFixtures.SnapshotEvent, "{not json")], keepOpen: true));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The server sent live statistics that this version of the Kyberware CLI cannot read.",
                "  Install the Kyberware CLI release that matches the server's version.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Theory]
    [InlineData(false, "the server closed it")]
    [InlineData(true, "it broke off")]
    public async Task A_stream_that_ends_before_its_first_snapshot_is_e7(bool breakAfter, string cause)
    {
        using CliHarness cli = await FailingStartAsync(
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.HeartbeatItem()], breakAfter: breakAfter));

        int exit = await cli.RunAsync("watch");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The live statistics stream ended before the first numbers arrived: " + cause + ".",
                "  Run the command again; `kyberware status` checks the server and the workspace.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    // ---------------------------------------------------------------------------------------------
    // The feed
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_json_feed_writes_one_line_per_event_and_reads_no_workspace_or_domains()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                """{"received_at":"2026-12-01T12:00:00+00:00","changed":true,"window_seconds":60,"clicks":184,"installs":23,"attributed":20,"conversions":4,"conversion_rate":0.0217,"active_webhooks":1,"deliveries_read":1,"deliveries_delivered":1,"deliveries_retrying":0,"deliveries_waiting":0,"deliveries_failed":0,"deliveries_given_up":0,"new_abuse_reports":0}""",
                """{"received_at":"2026-12-01T12:00:00+00:00","changed":false,"window_seconds":60,"clicks":184,"installs":23,"attributed":20,"conversions":4,"conversion_rate":0.0217,"active_webhooks":1,"deliveries_read":1,"deliveries_delivered":1,"deliveries_retrying":0,"deliveries_waiting":0,"deliveries_failed":0,"deliveries_given_up":0,"new_abuse_reports":0}""",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        Assert.Equal(
            [
                "GET /api/v1/analytics/stream",
                "GET /api/v1/webhooks",
                "GET /api/v1/webhooks/deliveries",
                "GET /api/v1/abuse-reports",
            ],
            cli.Requests.Select(request => request.Method.Method + " " + request.Uri.AbsolutePath).ToArray());
        StatusTestSupport.AssertReadsOnly(cli);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_feed_into_a_pipe_reads_no_key_and_ends_with_ctrl_c()
    {
        using CliHarness cli = new();
        using CancellationTokenSource cancellation = new();
        cli.Cancellation = cancellation;
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.OnRequest(HttpMethod.Get, WorkspaceFixtures.AbuseReportsPath, cancellation.Cancel);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch", "--json");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(1, cli.Keys.Waiting);
        Assert.Contains("✗ The command was cancelled.", cli.StderrLines);
    }

    [Fact]
    public async Task A_feed_into_a_pipe_goes_through_the_byte_stream_of_standard_output_as_utf8()
    {
        using CliHarness cli = new();
        using CancellationTokenSource cancellation = new();
        cli.Cancellation = cancellation;
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        // Ctrl+C once the stream waits for more, after the first record was written.
        cli.OnBodyEnd = cancellation.Cancel;

        int exit = await cli.RunAsync("watch", "--json");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Empty(cli.Stdout);
        string feed = Encoding.UTF8.GetString(cli.StdoutBytes.ToArray());
        Assert.StartsWith("""{"received_at":"2026-12-01T12:00:00+00:00","changed":true,"window_seconds":60,"clicks":184,""", feed, StringComparison.Ordinal);
        Assert.EndsWith("}\n", feed, StringComparison.Ordinal);
        Assert.DoesNotContain("﻿", feed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_feed_into_a_pipe_whose_reader_went_away_ends_with_E8()
    {
        using CliHarness cli = new() { StdoutBytesFailure = () => new IOException("Broken pipe") };
        using CancellationTokenSource cancellation = new();
        cli.Cancellation = cancellation;
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        // Without E8 the feed would run on; Ctrl+C once the stream waits for more ends such a run with 130.
        cli.OnBodyEnd = cancellation.Cancel;

        int exit = await cli.RunAsync("watch", "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ Cannot write the feed to standard output: Broken pipe.",
                "  Check that the program or file that receives the feed is still there.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task The_yaml_feed_writes_one_document_per_event()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(2, lines.Count(line => line == "---"));
        Assert.Equal("---", lines[0]);
        Assert.Equal("received_at: \"2026-12-01T12:00:00+00:00\"", lines[1]);
        Assert.Equal("changed: true", lines[2]);
        Assert.Contains("changed: false", lines);
        Assert.Contains("conversion_rate: 0.0217", lines);
        Assert.Contains("new_abuse_reports: 0", lines);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task The_csv_feed_writes_the_header_and_one_row_per_event()
    {
        using CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Keys.Press('q');

        int exit = await cli.RunAsync("watch", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "received_at,changed,window_seconds,clicks,installs,attributed,conversions,conversion_rate,active_webhooks,deliveries_read,deliveries_delivered,deliveries_retrying,deliveries_waiting,deliveries_failed,deliveries_given_up,new_abuse_reports",
                "2026-12-01T12:00:00.0000000+00:00,true,60,184,23,20,4,0.0217,1,1,1,0,0,0,0,0",
                "2026-12-01T12:00:00.0000000+00:00,false,60,184,23,20,4,0.0217,1,1,1,0,0,0,0,0",
            ],
            cli.StdoutLines);
        Assert.Contains("\r\n", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_feed_needs_no_terminal_and_names_its_filters_in_the_query()
    {
        using CliHarness cli = new();
        using CancellationTokenSource cancellation = new();
        cli.Cancellation = cancellation;
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.OnRequest(HttpMethod.Get, WorkspaceFixtures.AbuseReportsPath, cancellation.Cancel);

        int exit = await cli.RunAsync(
            "watch",
            "--json",
            "--interval",
            "30s",
            "--last",
            "1h",
            "--country",
            "svk",
            "--platform",
            "BOT");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(
            ["country=SK", "from=2026-12-01T11:00:00Z", "include_bots=true", "interval_seconds=30", "platform=bot"],
            WatchTestData.QueryPairs(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath)[0].Uri));
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    /// <summary>A harness whose standard streams are terminals that can draw the panel; colors stay off.</summary>
    private static CliHarness Terminal()
    {
        CliHarness cli = new() { Interactive = true };
        cli.Variables["TERM"] = "xterm-256color";
        return cli;
    }

    /// <summary>A signed-in terminal harness whose first stream request gets the answer of <paramref name="answer"/>.</summary>
    private static async Task<CliHarness> FailingStartAsync(Func<HttpResponseMessage> answer)
    {
        CliHarness cli = Terminal();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerWith(HttpMethod.Get, WatchTestData.StreamPath, _ => answer());
        return cli;
    }

    /// <summary>The events of a stream: a snapshot and a heartbeat.</summary>
    private static (string Event, string Data)[] Events() =>
        [AnalyticsFixtures.SnapshotItem(184, 23, 20, 4, 0.0217m), AnalyticsFixtures.HeartbeatItem()];

    /// <summary>
    /// Answers the workspace, a stream that stays open after a snapshot and a heartbeat, one active webhook with one
    /// delivered delivery, no new abuse report and a domain that passed its checks.
    /// </summary>
    private static void AnswerWorkspace(CliHarness cli)
    {
        cli.AnswerTenant();
        cli.AnswerEventStream(WatchTestData.StreamPath, Events(), keepOpen: true);
        StatusTestSupport.AnswerWebhooks(cli, WorkspaceFixtures.WebhookObject());
        StatusTestSupport.AnswerDeliveries(
            cli,
            WorkspaceFixtures.DeliveryObject(responseCode: 200, createdAt: "2026-12-01T11:59:30+00:00"));
        StatusTestSupport.AnswerAbuseReports(cli, 0);
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
    }

    /// <summary>The title of the panel for the harness's workspace.</summary>
    private static string WorkspaceTitle() => "Kyberware CLI " + CliApplication.ProductVersion + " · workspace Acme Corp";

    /// <summary>The panel of <see cref="AnswerWorkspace"/> in the harness's box of 100 columns.</summary>
    private static string[] ExpectedPanel(string title, string webhooksRow) =>
    [
        Top(title, "12:00:00"),
        Line("Last minute · bots excluded"),
        Line(string.Empty),
        Line("Clicks".PadRight(13) + "184".PadLeft(9) + "   ▄▄"),
        Line("Installs".PadRight(13) + "23".PadLeft(9) + "   ▄▄"),
        Line("Attributed".PadRight(13) + "20".PadLeft(9) + "   ▄▄"),
        Line("Conversions".PadRight(13) + "4".PadLeft(9) + "   ▄▄"),
        Line(string.Empty),
        Line(webhooksRow),
        Line("Abuse        ✓ 0 new reports"),
        Line("Domains      ✓ 1 domain passed its last check"),
        Line(string.Empty),
        Line("Recent deliveries"),
        Line("  11:59:30  ✓ 200  link.created"),
        "╰─ q quit · p pause · every 5 s " + new string('─', 100 - 8 - 28 - 15) + " go.example.test ─╯",
    ];

    /// <summary>A content line of a box of 100 columns.</summary>
    private static string Line(string content) => "│ " + content.PadRight(96) + " │";

    /// <summary>The top line of a box of 100 columns.</summary>
    private static string Top(string title, string right) =>
        "╭─ " + title + " " + new string('─', 100 - 8 - title.Length - right.Length) + " " + right + " ─╮";

    private static Option OptionOf(Command command, string name) => command.Options.Single(option => option.Name == name);

    [GeneratedRegex(@"\u001b\[[0-9;]*m", RegexOptions.CultureInvariant)]
    private static partial Regex StyleSequence();
}
