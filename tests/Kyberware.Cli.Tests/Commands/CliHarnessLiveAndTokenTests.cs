using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// The harness additions of part 7: scripted keys, the fake token source and browser, event streams,
/// streamed downloads, the analytics fixtures and prompts that know their stream.
/// </summary>
public sealed class CliHarnessLiveAndTokenTests
{
    /// <summary>The analytics stream path, as the fake server answers it.</summary>
    private const string StreamPath = "/api/v1/analytics/stream";

    /// <summary>The workspace export path, as the fake server answers it.</summary>
    private const string ExportPath = "/api/v1/exports/tenant";

    [Fact]
    public void Scripted_keys_are_read_in_order_with_their_character_and_key()
    {
        ScriptedKeys keys = new();
        keys.Press('q');
        keys.Press('Q');
        keys.Press('1');
        keys.Press(ConsoleKey.Escape);
        keys.Press(ConsoleKey.Enter);
        keys.Press(ConsoleKey.UpArrow);

        Assert.True(keys.IsAvailable);
        Assert.Equal(6, keys.Waiting);
        List<ConsoleKeyInfo> read = [];
        while (keys.TryReadKey(out ConsoleKeyInfo key))
        {
            read.Add(key);
        }

        Assert.Equal(
            new[]
            {
                ('q', ConsoleKey.Q),
                ('Q', ConsoleKey.Q),
                ('1', (ConsoleKey)0),
                ('\u001b', ConsoleKey.Escape),
                ('\r', ConsoleKey.Enter),
                ('\0', ConsoleKey.UpArrow),
            },
            read.Select(pressed => (pressed.KeyChar, pressed.Key)).ToArray());
        Assert.All(read, pressed => Assert.Equal((ConsoleModifiers)0, pressed.Modifiers));
        Assert.Equal(0, keys.Waiting);
        Assert.False(keys.TryReadKey(out _));
    }

    [Fact]
    public async Task Keys_pressed_from_several_threads_are_all_read_once()
    {
        ScriptedKeys keys = new();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            () =>
            {
                for (int i = 0; i < 250; i++)
                {
                    keys.Press('p');
                }
            },
            TestContext.Current.CancellationToken)));

        int read = 0;
        while (keys.TryReadKey(out _))
        {
            read++;
        }

        Assert.Equal(2000, read);
    }

    [Fact]
    public void The_fake_tokens_are_JWT_shaped_and_different()
    {
        const string JwtShape = @"^eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]+$";

        Assert.Matches(JwtShape, FakeTokenSource.AccessToken);
        Assert.Matches(JwtShape, FakeTokenSource.RenewedAccessToken);
        Assert.NotEqual(FakeTokenSource.AccessToken, FakeTokenSource.RenewedAccessToken);
    }

    [Fact]
    public async Task The_fake_token_source_hands_out_renews_and_records_every_call_with_its_log()
    {
        FakeTokenSource tokens = new();
        TokenSourceLog first = new(_ => { }, null);
        TokenSourceLog second = new(null, _ => { });

        string sent = await tokens.GetAsync(first, TestContext.Current.CancellationToken);
        string? renewed = await tokens.RenewAsync(sent, second, TestContext.Current.CancellationToken);
        string next = await tokens.GetAsync(TokenSourceLog.None, TestContext.Current.CancellationToken);
        tokens.RenewTo = null;
        string? refused = await tokens.RenewAsync(next, TokenSourceLog.None, TestContext.Current.CancellationToken);

        Assert.Equal(FakeTokenSource.AccessToken, sent);
        Assert.Equal(FakeTokenSource.RenewedAccessToken, renewed);
        Assert.Equal(FakeTokenSource.RenewedAccessToken, next);
        Assert.Null(refused);
        Assert.Equal(FakeTokenSource.RenewedAccessToken, tokens.Current);
        Assert.Equal(2, tokens.GetCalls);
        Assert.Equal(2, tokens.RenewCalls);
        Assert.Equal(new[] { FakeTokenSource.AccessToken, FakeTokenSource.RenewedAccessToken }, tokens.Rejected);
        Assert.Equal(4, tokens.Logs.Count);
        Assert.Same(first, tokens.Logs[0]);
        Assert.Same(second, tokens.Logs[1]);
        Assert.Same(TokenSourceLog.None, tokens.Logs[2]);
    }

    [Fact]
    public async Task The_fake_token_source_fails_with_the_same_instance_and_writes_a_renewal_notice_once()
    {
        FakeTokenSource tokens = new();
        CliException ended = new("Your single sign-on session has ended.", ExitCodes.Unauthorized);
        CliException unreachable = new("Cannot reach the identity provider.", ExitCodes.ServerError);
        List<string> notices = [];
        TokenSourceLog log = new(null, notices.Add);

        tokens.GetFailure = ended;
        CliException get = await Assert.ThrowsAsync<CliException>(() => tokens.GetAsync(log, TestContext.Current.CancellationToken));
        tokens.GetFailure = null;
        tokens.RenewFailure = unreachable;
        CliException renew = await Assert.ThrowsAsync<CliException>(
            () => tokens.RenewAsync(FakeTokenSource.AccessToken, log, TestContext.Current.CancellationToken));
        tokens.RenewFailure = null;
        tokens.RenewalNotice = "The renewed sign-in could not be stored.";
        await tokens.RenewAsync(FakeTokenSource.AccessToken, log, TestContext.Current.CancellationToken);
        await tokens.RenewAsync(FakeTokenSource.RenewedAccessToken, log, TestContext.Current.CancellationToken);

        Assert.Same(ended, get);
        Assert.Same(unreachable, renew);
        Assert.Equal(new[] { "The renewed sign-in could not be stored." }, notices);
        Assert.Null(tokens.RenewalNotice);
        Assert.Equal(1, tokens.GetCalls);
        Assert.Equal(3, tokens.RenewCalls);
    }

    [Fact]
    public async Task A_cancelled_call_to_the_fake_token_source_records_nothing()
    {
        FakeTokenSource tokens = new();
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tokens.GetAsync(TokenSourceLog.None, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tokens.RenewAsync(FakeTokenSource.AccessToken, TokenSourceLog.None, cancelled.Token));

        Assert.Equal(0, tokens.GetCalls);
        Assert.Equal(0, tokens.RenewCalls);
        Assert.Empty(tokens.Logs);
    }

    [Fact]
    public void The_fake_browser_records_every_address_and_follows_it_only_when_available()
    {
        FakeBrowser browser = new();
        List<Uri> followed = [];
        browser.OnOpen = followed.Add;
        Uri first = new("https://login.example.com/realms/kyberware/auth?state=a");
        Uri second = new("https://login.example.com/realms/kyberware/auth?state=b");

        bool opened = browser.TryOpen(first);
        browser.Available = false;
        bool failed = browser.TryOpen(second);

        Assert.True(opened);
        Assert.False(failed);
        Assert.Equal(new[] { first, second }, browser.Opened);
        Assert.Equal(new[] { first }, followed);
    }

    [Fact]
    public void An_event_stream_body_has_one_data_line_per_line_and_a_blank_line_after_each_event()
    {
        string body = CliHarness.EventStreamBody(
        [
            (AnalyticsFixtures.SnapshotEvent, "{\"clicks\":1}"),
            AnalyticsFixtures.HeartbeatItem(),
            ("note", "first\nsecond"),
        ]);

        Assert.Equal(
            "event: snapshot\ndata: {\"clicks\":1}\n\nevent: heartbeat\ndata: \n\nevent: note\ndata: first\ndata: second\n\n",
            body);
    }

    [Fact]
    public async Task An_event_stream_answer_carries_its_media_type_date_and_events()
    {
        DateTimeOffset date = new(2026, 12, 1, 12, 5, 0, TimeSpan.Zero);
        using HttpResponseMessage response = CliHarness.EventStreamResponse([AnalyticsFixtures.HeartbeatItem()], serverDate: date);
        using HttpResponseMessage html = CliHarness.EventStreamResponse([], mediaType: "text/html");

        string text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(date, response.Headers.Date);
        Assert.Equal("event: heartbeat\ndata: \n\n", text);
        Assert.Equal("text/html", html.Content.Headers.ContentType?.MediaType);
        Assert.Null(html.Headers.Date);
    }

    [Fact]
    public async Task A_broken_event_stream_throws_after_its_events()
    {
        using HttpResponseMessage response = CliHarness.EventStreamResponse([AnalyticsFixtures.HeartbeatItem()], breakAfter: true);
        await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        byte[] buffer = new byte[1024];

        int first = await body.ReadAsync(buffer, TestContext.Current.CancellationToken);

        Assert.Equal("event: heartbeat\ndata: \n\n", Encoding.UTF8.GetString(buffer, 0, first));
        await Assert.ThrowsAsync<IOException>(() => body.ReadAsync(buffer, TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public async Task A_held_event_stream_waits_after_its_events_until_cancelled_or_disposed()
    {
        using HttpResponseMessage response = CliHarness.EventStreamResponse([AnalyticsFixtures.HeartbeatItem()], keepOpen: true);
        await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        byte[] buffer = new byte[1024];
        using CancellationTokenSource giveUp = new();

        int first = await body.ReadAsync(buffer, TestContext.Current.CancellationToken);
        Task<int> cancelledRead = body.ReadAsync(buffer, giveUp.Token).AsTask();
        bool waitedBeforeCancel = !cancelledRead.IsCompleted;
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledRead);
        Task<int> disposedRead = body.ReadAsync(buffer, TestContext.Current.CancellationToken).AsTask();
        bool waitedBeforeDispose = !disposedRead.IsCompleted;
        response.Dispose();

        Assert.Equal("event: heartbeat\ndata: \n\n", Encoding.UTF8.GetString(buffer, 0, first));
        Assert.True(waitedBeforeCancel);
        Assert.True(waitedBeforeDispose);
        Assert.Equal(0, await disposedRead);
    }

    [Fact]
    public async Task An_answered_event_stream_is_a_new_answer_for_every_request_and_takes_a_request_hook()
    {
        using CliHarness cli = new();
        int hooked = 0;
        cli.AnswerEventStream(StreamPath, [AnalyticsFixtures.SnapshotItem(3, 1, 1, 0, 0.0000m)]);
        cli.OnRequest(StreamPath, () => hooked++);
        HttpClient http = cli.CreateContext().HttpClients();
        Uri stream = new(CliHarness.Server + StreamPath);

        using HttpResponseMessage first = await http.GetAsync(
            stream,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        using HttpResponseMessage second = await http.GetAsync(
            stream,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        string firstText = await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        string secondText = await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        string expected =
            "event: snapshot\ndata: {\"clicks\":3,\"installs\":1,\"attributed\":1,\"conversions\":0,\"conversion_rate\":0.0000}\n\n";
        Assert.Equal(expected, firstText);
        Assert.Equal(expected, secondText);
        Assert.Equal(2, hooked);
    }

    [Fact]
    public async Task A_request_hook_on_a_method_route_runs_before_each_answer()
    {
        using CliHarness cli = new();
        int hooked = 0;
        cli.AnswerSequence(
            HttpMethod.Get,
            StreamPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.ServiceUnavailable, "dependency-unavailable"),
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.HeartbeatItem()]));
        cli.OnRequest(HttpMethod.Get, StreamPath, () => hooked++);
        HttpClient http = cli.CreateContext().HttpClients();
        Uri stream = new(CliHarness.Server + StreamPath);

        using HttpResponseMessage first = await http.GetAsync(
            stream,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        using HttpResponseMessage second = await http.GetAsync(
            stream,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal("text/event-stream", second.Content.Headers.ContentType?.MediaType);
        Assert.Equal(2, hooked);
    }

    [Fact]
    public async Task A_download_is_streamed_without_a_length_and_names_the_suggested_file()
    {
        using CliHarness cli = new();
        byte[] archive = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4, 5];
        cli.AnswerDownload(ExportPath, archive, "application/zip", "kyberware-export-acme-20261201120000.zip");
        HttpClient http = cli.CreateContext().HttpClients();

        using HttpResponseMessage response = await http.GetAsync(
            new Uri(CliHarness.Server + ExportPath),
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        long? length = response.Content.Headers.ContentLength;
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

        Assert.Null(length);
        Assert.Equal(archive, bytes);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("kyberware-export-acme-20261201120000.zip", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Equal("kyberware-export-acme-20261201120000.zip", response.Content.Headers.ContentDisposition?.FileNameStar);
    }

    [Fact]
    public async Task A_download_without_a_suggested_name_has_no_disposition()
    {
        using HttpResponseMessage response = CliHarness.DownloadResponse([1, 2, 3], "text/csv");

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_download_can_break_off_after_some_bytes_as_the_connection_ends()
    {
        using HttpResponseMessage response = CliHarness.DownloadResponse([1, 2, 3, 4, 5, 6], "application/zip", breakAfter: 3);
        await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        using MemoryStream received = new();

        HttpIOException broken = await Assert.ThrowsAsync<HttpIOException>(
            () => body.CopyToAsync(received, TestContext.Current.CancellationToken));

        Assert.Equal(HttpRequestError.ResponseEnded, broken.HttpRequestError);
        Assert.Equal(new byte[] { 1, 2, 3 }, received.ToArray());
    }

    [Fact]
    public async Task A_download_can_stall_after_some_bytes_until_the_reader_gives_up()
    {
        using HttpResponseMessage response = CliHarness.DownloadResponse([1, 2, 3, 4, 5, 6], "application/zip", stallAfter: 2);
        await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        byte[] buffer = new byte[16];
        using CancellationTokenSource idle = new();

        int first = await body.ReadAsync(buffer, TestContext.Current.CancellationToken);
        Task<int> stalled = body.ReadAsync(buffer, idle.Token).AsTask();
        bool waited = !stalled.IsCompleted;
        await idle.CancelAsync();

        Assert.Equal(2, first);
        Assert.True(waited);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stalled);
    }

    [Fact]
    public async Task The_body_end_hook_can_press_Ctrl_C_while_a_download_stalls()
    {
        using CliHarness cli = new();
        using CancellationTokenSource interrupt = new();
        int ends = 0;
        cli.AnswerDownload(ExportPath, [1, 2, 3, 4], "application/zip", stallAfter: 2);
        cli.OnBodyEnd = () =>
        {
            ends++;
            interrupt.Cancel();
        };
        HttpClient http = cli.CreateContext().HttpClients();

        using HttpResponseMessage response = await http.GetAsync(
            new Uri(CliHarness.Server + ExportPath),
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        using MemoryStream received = new();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => body.CopyToAsync(received, interrupt.Token));

        Assert.Equal(new byte[] { 1, 2 }, received.ToArray());
        Assert.Equal(1, ends);
    }

    [Fact]
    public void A_scripted_body_cannot_both_break_off_and_be_held_open()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            using ScriptedBodyStream body = new([], () => new IOException(), holdOpen: true);
        });
    }

    [Fact]
    public void The_analytics_fixtures_have_the_server_shapes_with_decimals_at_their_scale()
    {
        DateTimeOffset day = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

        string snapshot = AnalyticsFixtures.Snapshot(1204, 87, 61, 9, 0.1240m);
        string series = AnalyticsFixtures.TimeSeries(
            "day",
            [AnalyticsFixtures.PointObject(day, 10, 2, 1)],
            AnalyticsFixtures.FunnelObject(10, 2, 1, 1, 0.1000m));
        string seriesWithoutTotals = AnalyticsFixtures.TimeSeries("hour", []);
        string breakdown = AnalyticsFixtures.Breakdown(
            "country",
            AnalyticsFixtures.RowObject("SK", 40, 4, ("EUR", 12.50m), (null, 3.0000m)),
            AnalyticsFixtures.RowObject("unknown", 2, 0));
        string quality = AnalyticsFixtures.Quality(
            5,
            2,
            1,
            0.7350m,
            AnalyticsFixtures.MatchTypeObject("deterministic_token", 5, 1.00m));

        Assert.Equal("""{"clicks":1204,"installs":87,"attributed":61,"conversions":9,"conversion_rate":0.1240}""", snapshot);
        Assert.Equal(
            """{"grain":"day","points":[{"bucket":"2026-11-30T00:00:00+00:00","clicks":10,"installs":2,"conversions":1}],"totals":{"clicks":10,"installs":2,"attributed":1,"conversions":1,"conversion_rate":0.1000}}""",
            series);
        Assert.Equal("""{"grain":"hour","points":[]}""", seriesWithoutTotals);
        Assert.Equal(
            """{"dimension":"country","rows":[{"key":"SK","clicks":40,"installs":4,"values":[{"currency":"EUR","value":12.50},{"value":3.0000}]},{"key":"unknown","clicks":2,"installs":0,"values":[]}]}""",
            breakdown);
        Assert.Equal(
            """{"deterministic":5,"probabilistic":2,"unmatched":1,"average_probabilistic_confidence":0.7350,"by_match_type":[{"match_type":"deterministic_token","count":5,"average_confidence":1.00}]}""",
            quality);
        Assert.Equal((AnalyticsFixtures.SnapshotEvent, snapshot), AnalyticsFixtures.SnapshotItem(1204, 87, 61, 9, 0.1240m));
    }

    [Fact]
    public async Task A_prompt_from_a_stream_shares_the_queues_and_records_its_stream()
    {
        ScriptedPrompt prompt = new();
        prompt.Confirmations.Enqueue(true);
        prompt.Answers.Enqueue("https://127.0.0.1:8400/callback?code=x");
        prompt.Answers.Enqueue("y");

        bool confirmed = await prompt.On(ScriptedPrompt.StandardOutput)
            .ConfirmAsync("Sign in with single sign-on?", true, TestContext.Current.CancellationToken);
        string pasted = await prompt.On(ScriptedPrompt.StandardError)
            .AskAsync("Paste the address your browser shows:", TestContext.Current.CancellationToken);
        string direct = await prompt.AskAsync("Direct?", TestContext.Current.CancellationToken);

        Assert.True(confirmed);
        Assert.Equal("https://127.0.0.1:8400/callback?code=x", pasted);
        Assert.Equal("y", direct);
        Assert.Equal(
            new[] { "Sign in with single sign-on?", "Paste the address your browser shows:", "Direct?" },
            prompt.Questions);
        Assert.Equal(
            new[] { ScriptedPrompt.StandardOutput, ScriptedPrompt.StandardError, ScriptedPrompt.OtherStream },
            prompt.QuestionStreams);
    }

    [Fact]
    public async Task An_interruption_set_on_the_harness_prompt_reaches_a_stream_prompt()
    {
        ScriptedPrompt prompt = new();
        int interruptions = 0;
        prompt.OnNextQuestion = () => interruptions++;

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => prompt.On(ScriptedPrompt.StandardError).AskAsync("Paste:", TestContext.Current.CancellationToken));

        Assert.Equal(1, interruptions);
        Assert.Null(prompt.OnNextQuestion);
    }

    [Fact]
    public async Task The_prompt_of_a_command_asks_on_standard_output()
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Prompt.Confirmations.Enqueue(false);
        CliContext context = cli.CreateContext();

        await context.Prompt.ConfirmAsync("Remove it?", false, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { ScriptedPrompt.StandardOutput }, cli.Prompt.QuestionStreams);
    }

    [Fact]
    public async Task Standard_output_as_bytes_can_be_a_closed_pipe()
    {
        using CliHarness cli = new() { StdoutBytesFailure = () => new IOException("Broken pipe") };
        CliContext context = cli.CreateContext();
        await using Stream output = context.OpenStandardOutput();

        IOException broken = await Assert.ThrowsAsync<IOException>(
            async () => await output.WriteAsync(new byte[] { 1, 2 }, TestContext.Current.CancellationToken));
        await output.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Broken pipe", broken.Message);
        Assert.Equal(0, cli.StdoutBytes.Length);
    }

    [Fact]
    public void Standard_input_can_be_redirected_while_output_and_error_stay_terminals()
    {
        using CliHarness cli = new() { Interactive = true, InputRedirected = true };

        CliEnvironment environment = cli.CreateEnvironment();
        cli.InputRedirected = false;
        CliEnvironment terminal = cli.CreateEnvironment();

        Assert.True(environment.IsInputRedirected);
        Assert.False(environment.IsOutputRedirected);
        Assert.False(environment.IsErrorRedirected);
        Assert.False(terminal.IsInputRedirected);
    }

    [Fact]
    public void Every_context_reads_the_harness_keys_and_opens_the_harness_browser()
    {
        using CliHarness cli = new();

        CliContext context = cli.CreateContext();

        Assert.Same(cli.Keys, context.KeyInput);
        Assert.Same(cli.Browser, context.Browser);
    }

    [Fact]
    public async Task A_token_sign_in_sends_the_fake_tokens_and_records_the_source_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerTenant();

        CliConfig config = await cli.LoadConfigAsync();
        CliContext context = cli.CreateContext();
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        TenantResponse tenant = await api.GetAsync<TenantResponse>(AuthCommands.TenantPath, null, TestContext.Current.CancellationToken);

        Assert.NotNull(cli.Tokens);
        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(ProfileSettings.OidcSignIn, config.Profiles[ProfileNames.Default].SignIn);
        Assert.Null(config.Profiles[ProfileNames.Default].KeyPrefix);
        Assert.Equal(0, cli.Store.Count);
        Assert.Same(cli.Tokens, profile.Tokens);
        (string name, ProfileSettings settings, _) = Assert.Single(cli.TokenSourceRequests);
        Assert.Equal(ProfileNames.Default, name);
        Assert.Equal(ProfileSettings.OidcSignIn, settings.SignIn);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Without_a_token_source_a_token_profile_is_not_signed_in()
    {
        using CliHarness cli = new() { NoTokenSource = true };
        await cli.SeedSignedInWithTokensAsync();

        CliContext context = cli.CreateContext();
        CliException refused = await Assert.ThrowsAsync<CliException>(
            () => context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, refused.ExitCode);
        Assert.Single(cli.TokenSourceRequests);
    }

    [Fact]
    public async Task The_bearer_check_accepts_the_given_credentials_and_the_leak_check_finds_a_token()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        HttpClient http = cli.CreateContext().HttpClients();
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(CliHarness.Server + "/api/v1/tenants/me"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", FakeTokenSource.RenewedAccessToken);
        using HttpResponseMessage response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken, FakeTokenSource.RenewedAccessToken);
        Assert.ThrowsAny<Exception>(() => cli.AssertBearerOnEveryRequest());
        cli.AssertNoSecretLeaked();
        cli.CreateContext().Stderr.WriteLine("token " + FakeTokenSource.RenewedAccessToken);
        Assert.ThrowsAny<Exception>(cli.AssertNoSecretLeaked);
    }
}
