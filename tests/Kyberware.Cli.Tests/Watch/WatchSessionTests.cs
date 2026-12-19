using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Watch;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// The timing of <see cref="WatchSession"/> in virtual time: backoffs, polls, stalls, <c>--stop-after</c>, notices,
/// keys and the end of a session, against the fake server of <see cref="CliHarness"/>.
/// </summary>
public sealed class WatchSessionTests
{
    private const string Esc = "\u001b";

    // ---------------------------------------------------------------------------------------------
    // Reconnects
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_routine_end_after_60_seconds_reconnects_at_once_without_a_notice()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(70));
        using PushStream first = new(WatchTestData.SnapshotText());
        rig.AnswerStream(() => WatchTestData.StreamAnswer(first), KeepOpen);
        for (int second = 10; second <= 60; second += 10)
        {
            rig.Time.At(TimeSpan.FromSeconds(second), () => first.Push(WatchTestData.HeartbeatText()));
        }

        rig.Time.At(TimeSpan.FromSeconds(61), first.End);

        WatchEnd end = await rig.RunAsync();

        Assert.Equal(WatchEnd.StopAfter, end);
        TimeSpan[] requests = rig.TimesOf(WatchTestData.StreamPath);
        Assert.Equal(2, requests.Length);
        Assert.InRange(requests[1], TimeSpan.FromSeconds(61), TimeSpan.FromSeconds(61.3));
        Assert.Empty(rig.Sink.Reports);
        Assert.Equal(8, rig.Sink.Records.Count);
        Assert.Equal(2, rig.Sink.Records.Count(record => record.Changed));
    }

    [Fact]
    public async Task A_clean_end_after_30_seconds_is_closed_and_waits_1_second()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(40));
        using PushStream first = new(WatchTestData.SnapshotText());
        rig.AnswerStream(() => WatchTestData.StreamAnswer(first), KeepOpen);
        rig.Time.At(TimeSpan.FromSeconds(15), () => first.Push(WatchTestData.HeartbeatText()));
        rig.Time.At(TimeSpan.FromSeconds(30), first.End);

        await rig.RunAsync();

        TimeSpan[] requests = rig.TimesOf(WatchTestData.StreamPath);
        Assert.Equal(2, requests.Length);
        Assert.InRange(requests[1], TimeSpan.FromSeconds(31), TimeSpan.FromSeconds(31.3));
        WatchNotice notice = Assert.Single(rig.Sink.Reports);
        Assert.True(notice.Warning);
        Assert.Matches(@"^The server closed the live stream\. Trying again at 12:00:31\.$", notice.Text);
    }

    [Fact]
    public async Task Three_503s_reconnect_after_1_3_and_7_seconds_and_the_next_event_clears_the_notice()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(20));
        rig.AnswerStream(Broken, Unavailable, Unavailable, Unavailable, KeepOpen);

        await rig.RunAsync();

        Assert.Equal(
            [TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(15)],
            rig.TimesOf(WatchTestData.StreamPath));
        Assert.Equal(
            [
                "The live stream broke off. Trying again at 12:00:01.",
                "The server answered HTTP 503. Trying again at 12:00:03.",
                "The server answered HTTP 503. Trying again at 12:00:07.",
                "The server answered HTTP 503. Trying again at 12:00:15.",
            ],
            rig.Sink.Reports.Select(notice => notice.Text).ToArray());
        Assert.All(rig.Sink.Reports, notice => Assert.True(notice.Warning));
        Assert.Null(rig.Sink.Notice);
        Assert.Equal(2, rig.Sink.Records.Count);
    }

    [Fact]
    public async Task Too_many_streams_wait_30_seconds()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(35));
        rig.AnswerStream(Broken, WatchTestData.TooManyStreams, KeepOpen);

        await rig.RunAsync();

        Assert.Equal(
            [TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(31)],
            rig.TimesOf(WatchTestData.StreamPath));
        Assert.Equal(
            "Too many live statistics streams are open for this workspace. Trying again at 12:00:31.",
            rig.Sink.Reports[1].Text);
    }

    [Fact]
    public async Task A_rate_limit_with_a_retry_after_of_45_seconds_waits_45_seconds()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(50));
        rig.AnswerStream(
            Broken,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(45)),
            KeepOpen);

        await rig.RunAsync();

        Assert.Equal(
            [TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(46)],
            rig.TimesOf(WatchTestData.StreamPath));
        Assert.Equal("The server's rate limit was reached. Trying again at 12:00:46.", rig.Sink.Reports[1].Text);
    }

    [Fact]
    public async Task A_silent_connection_is_stalled_at_the_idle_limit_and_its_late_data_is_ignored()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(40));
        using PushStream first = new(WatchTestData.SnapshotText());
        rig.AnswerStream(() => WatchTestData.StreamAnswer(first), KeepOpen);
        rig.Time.At(TimeSpan.FromSeconds(35), () => first.Push(WatchTestData.SnapshotText(clicks: 999)));

        await rig.RunAsync();

        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(31)], rig.TimesOf(WatchTestData.StreamPath));
        Assert.Equal("No news from the server for 30 seconds. Trying again at 12:00:31.", Assert.Single(rig.Sink.Reports).Text);
        Assert.True(first.ReadCancelled, "The silent connection was not abandoned.");
        Assert.DoesNotContain(rig.Sink.Records, record => record.Clicks == 999);
    }

    [Fact]
    public async Task An_endless_data_line_is_e6_closes_the_connection_and_waits_1_second()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(3));
        using EndlessStream endless = new(WatchTestData.SnapshotText() + "event: snapshot\ndata: ", "a");
        rig.AnswerStream(() => WatchTestData.StreamAnswer(endless), KeepOpen);

        await rig.RunAsync();

        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(1)], rig.TimesOf(WatchTestData.StreamPath));
        Assert.Equal(
            "The server sent live statistics that this version of the Kyberware CLI cannot read. Trying again at 12:00:01.",
            rig.Sink.Reports[0].Text);
        Assert.True(endless.IsDisposed, "The connection with the endless event was not closed.");
    }

    [Theory]
    [InlineData("stream")]
    [InlineData("read")]
    public async Task A_401_ends_the_session_after_the_terminal_was_restored(string where)
    {
        using Rig rig = new(stopAfter: TimeSpan.FromMinutes(2));
        if (where == "stream")
        {
            rig.AnswerStream(Broken, () => WorkspaceFixtures.StatusResponse(HttpStatusCode.Unauthorized));
        }
        else
        {
            rig.AnswerStream(KeepOpen);
            rig.Cli.AnswerSequence(
                HttpMethod.Get,
                WorkspaceFixtures.AbuseReportsPath,
                () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.AbuseReports(0)),
                () => WorkspaceFixtures.StatusResponse(HttpStatusCode.Unauthorized));
        }

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => rig.RunAsync());

        Assert.Equal(401, error.StatusCode);
        Assert.Equal(1, rig.Sink.Stops);
        Assert.Equal("stop", rig.Events.Last(item => item is "start" or "stop"));
    }

    [Theory]
    [InlineData("stream", 4)]
    [InlineData("stream", 5)]
    [InlineData("read", 4)]
    [InlineData("read", 5)]
    public async Task A_sign_in_that_ended_or_failed_its_checks_ends_the_session_after_one_attempt(string where, int exitCode)
    {
        using Rig rig = new(stopAfter: TimeSpan.FromMinutes(2));
        await rig.Cli.SeedSignedInWithTokensAsync();
        FakeTokenSource tokens = rig.Cli.Tokens!;
        CliException failure = new("The sign-in ended.", exitCode, "Sign in again with `kyberware login`.");
        Func<HttpResponseMessage> firstAnswer = where == "stream" ? Broken : KeepOpen;
        rig.AnswerStream(firstAnswer, KeepOpen);
        rig.AnswerTimed(WorkspaceFixtures.AbuseReportsPath, () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.AbuseReports(0)));
        rig.Time.At(where == "stream" ? TimeSpan.FromSeconds(0.5) : TimeSpan.FromSeconds(50), () => tokens.GetFailure = failure);

        CliException error = await Assert.ThrowsAsync<CliException>(() => rig.RunAsync(seed: false));

        Assert.Same(failure, error);

        // The open stream of the read case stalls once, at 30 seconds, and connects again at 31 with a valid sign-in.
        Assert.Equal(where == "stream" ? Seconds(0) : Seconds(0, 31), rig.TimesOf(WatchTestData.StreamPath));
        Assert.Single(rig.TimesOf(WorkspaceFixtures.AbuseReportsPath));
        Assert.Equal(1, rig.Sink.Stops);
    }

    [Fact]
    public async Task An_identity_provider_that_cannot_be_reached_is_transient_with_backoff()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(5));
        await rig.Cli.SeedSignedInWithTokensAsync();
        FakeTokenSource tokens = rig.Cli.Tokens!;
        rig.AnswerStream(Broken, KeepOpen);
        rig.Time.At(
            TimeSpan.FromSeconds(0.5),
            () => tokens.GetFailure = new CliException(
                "Cannot reach the identity provider at https://id.example.com: the request timed out.\nSecond line.",
                ExitCodes.ServerError));
        rig.Time.At(TimeSpan.FromSeconds(2), () => tokens.GetFailure = null);

        WatchEnd end = await rig.RunAsync(seed: false);

        Assert.Equal(WatchEnd.StopAfter, end);
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(3)], rig.TimesOf(WatchTestData.StreamPath));
        Assert.Equal(
            "Cannot reach the identity provider at https://id.example.com: the request timed out. Trying again at 12:00:03.",
            rig.Sink.Reports[1].Text);
        Assert.Null(rig.Sink.Notice);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, ExitCodes.Unauthorized, "This API key may not read statistics: that needs a key with the analytics:read scope.")]
    [InlineData(HttpStatusCode.NotFound, ExitCodes.NotFound, "This server has no live statistics stream.")]
    public async Task A_refused_permission_or_a_missing_stream_on_a_reconnect_ends_the_session(
        HttpStatusCode status,
        int exitCode,
        string message)
    {
        using Rig rig = new(stopAfter: TimeSpan.FromMinutes(1));
        rig.AnswerStream(Broken, () => WorkspaceFixtures.StatusResponse(status));

        CliException error = await Assert.ThrowsAsync<CliException>(() => rig.RunAsync());

        Assert.Equal(message, error.Message);
        Assert.Equal(exitCode, error.ExitCode);
        Assert.Equal(1, rig.Sink.Stops);
    }

    // ---------------------------------------------------------------------------------------------
    // Background reads
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_background_reads_follow_their_schedule()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(301));
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig);

        await rig.RunAsync();

        Assert.Equal(Seconds(0, 300), rig.TimesOf(WorkspaceFixtures.WebhooksPath));
        Assert.Equal(Seconds(0, 30, 60, 90, 120, 150, 180, 210, 240, 270, 300), rig.TimesOf(WorkspaceFixtures.DeliveriesPath));
        Assert.Equal(Seconds(0, 60, 120, 180, 240, 300), rig.TimesOf(WorkspaceFixtures.AbuseReportsPath));
        Assert.Equal(Seconds(0, 300), rig.TimesOf(WorkspaceFixtures.DomainsPath));
        Assert.Equal(
            [WatchTestData.StreamPath, WorkspaceFixtures.WebhooksPath, WorkspaceFixtures.DeliveriesPath, WorkspaceFixtures.AbuseReportsPath, WorkspaceFixtures.DomainsPath],
            rig.Cli.Requests.Take(5).Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.All(rig.Cli.Requests, request => Assert.False(request.Headers.ContainsKey("Idempotency-Key")));
    }

    [Fact]
    public async Task A_read_never_overlaps_itself()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(100));
        using PushStream held = new();
        rig.AnswerStream(KeepOpen);
        rig.AnswerTimed(
            WorkspaceFixtures.AbuseReportsPath,
            () => Json(held),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.AbuseReports(0)));
        rig.Time.At(
            TimeSpan.FromSeconds(90),
            () =>
            {
                held.Push(WorkspaceFixtures.AbuseReports(1));
                held.End();
            });

        await rig.RunAsync();

        TimeSpan[] reads = rig.TimesOf(WorkspaceFixtures.AbuseReportsPath);
        Assert.Equal(2, reads.Length);
        Assert.Equal(TimeSpan.Zero, reads[0]);
        Assert.InRange(reads[1], TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(90.3));
    }

    [Fact]
    public async Task No_deliveries_are_read_without_an_active_webhook()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromMinutes(2));
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig, WorkspaceFixtures.WebhookObject(isActive: false));

        await rig.RunAsync();

        Assert.Empty(rig.TimesOf(WorkspaceFixtures.DeliveriesPath));
        Assert.Single(rig.TimesOf(WorkspaceFixtures.WebhooksPath));
    }

    [Fact]
    public async Task A_delivery_of_an_unknown_webhook_reads_the_webhooks_once_more()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromMinutes(2));
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig);
        rig.AnswerTimed(
            WorkspaceFixtures.WebhooksPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.Webhooks(WorkspaceFixtures.WebhookObject())),
            () => CliHarness.JsonResponse(
                HttpStatusCode.OK,
                WorkspaceFixtures.Webhooks(
                    WorkspaceFixtures.WebhookObject(),
                    WorkspaceFixtures.WebhookObject(WorkspaceFixtures.OtherWebhookId, url: WatchTestData.OtherWebhookUrl))));
        rig.AnswerTimed(
            WorkspaceFixtures.DeliveriesPath,
            () => CliHarness.JsonResponse(
                HttpStatusCode.OK,
                WorkspaceFixtures.Deliveries(
                    WorkspaceFixtures.DeliveryObject(1),
                    WorkspaceFixtures.DeliveryObject(2, WorkspaceFixtures.OtherWebhookId))));

        await rig.RunAsync();

        Assert.Equal([TimeSpan.Zero, TimeSpan.Zero], rig.TimesOf(WorkspaceFixtures.WebhooksPath));
        Assert.Equal(Seconds(0, 30, 60, 90, 120), rig.TimesOf(WorkspaceFixtures.DeliveriesPath));
    }

    [Fact]
    public async Task A_403_on_a_read_hides_its_row_and_stops_its_reads()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(150));
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig);
        rig.AnswerTimed(WorkspaceFixtures.AbuseReportsPath, () => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));
        rig.CaptureAt(TimeSpan.FromSeconds(140));

        await rig.RunAsync();

        Assert.Single(rig.TimesOf(WorkspaceFixtures.AbuseReportsPath));
        RowView abuse = rig.Sink.Captured[^1].View.Rows.Single(row => row.Label == "Abuse");
        Assert.Equal("this key may not see them (needs a key with links:read)", abuse.Segments[1].Text);
    }

    [Fact]
    public async Task A_500_on_a_read_shows_could_not_be_read_and_is_tried_again_at_its_next_time()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(75));
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig);
        rig.AnswerTimed(
            WorkspaceFixtures.AbuseReportsPath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.AbuseReports(2)));
        rig.CaptureAt(TimeSpan.FromSeconds(30));
        rig.CaptureAt(TimeSpan.FromSeconds(70));

        await rig.RunAsync();

        Assert.Equal(Seconds(0, 60), rig.TimesOf(WorkspaceFixtures.AbuseReportsPath));
        Assert.StartsWith(
            "could not be read: ",
            rig.Sink.Captured[0].View.Rows.Single(row => row.Label == "Abuse").Segments[1].Text,
            StringComparison.Ordinal);
        Assert.Equal("2 new reports", rig.Sink.Captured[1].View.Rows.Single(row => row.Label == "Abuse").Segments[1].Text);
    }

    [Fact]
    public async Task The_feed_reads_no_domains()
    {
        using Rig rig = new(panel: false, stopAfter: TimeSpan.FromMinutes(6));
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig);

        await rig.RunAsync();

        Assert.Empty(rig.TimesOf(WorkspaceFixtures.DomainsPath));
        Assert.NotEmpty(rig.TimesOf(WorkspaceFixtures.AbuseReportsPath));
    }

    [Fact]
    public async Task Outstanding_reads_are_awaited_at_the_end()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(5));
        using PushStream held = new();
        rig.AnswerStream(KeepOpen);
        rig.AnswerTimed(WorkspaceFixtures.AbuseReportsPath, () => Json(held));

        await rig.RunAsync();

        Assert.True(held.ReadCancelled || held.IsDisposed, "The read that was still running was not ended.");
    }

    // ---------------------------------------------------------------------------------------------
    // Ending, keys, pause
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Stop_after_ends_the_session_at_its_time()
    {
        using Rig rig = new(stopAfter: TimeSpan.FromMinutes(2));
        rig.AnswerStream(KeepOpen);

        WatchEnd end = await rig.RunAsync();

        Assert.Equal(WatchEnd.StopAfter, end);
        Assert.InRange(rig.Time.Elapsed, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2) + TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, rig.Sink.Stops);
    }

    [Theory]
    [InlineData("q")]
    [InlineData("Q")]
    [InlineData("Escape")]
    public async Task A_quit_key_ends_the_session_and_other_keys_are_ignored(string key)
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromMinutes(1));
        rig.AnswerStream(KeepOpen);
        rig.Time.At(
            TimeSpan.FromSeconds(2),
            () =>
            {
                rig.Cli.Keys.Press('x');
                rig.Cli.Keys.Press(ConsoleKey.Enter);
                if (key == "Escape")
                {
                    rig.Cli.Keys.Press(ConsoleKey.Escape);
                }
                else
                {
                    rig.Cli.Keys.Press(key[0]);
                }
            });

        WatchEnd end = await rig.RunAsync();

        Assert.Equal(WatchEnd.Quit, end);
        Assert.InRange(rig.Time.Elapsed, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.1));
        Assert.Equal(0, rig.Cli.Keys.Waiting);
    }

    [Fact]
    public async Task P_freezes_the_panel_while_samples_and_records_go_on_and_p_resumes()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(6));
        using PushStream stream = new(WatchTestData.SnapshotText(clicks: 1));
        rig.AnswerStream(() => WatchTestData.StreamAnswer(stream));
        rig.Time.At(TimeSpan.FromSeconds(1), () => rig.Cli.Keys.Press('p'));
        rig.Time.At(TimeSpan.FromSeconds(2), () => stream.Push(WatchTestData.SnapshotText(clicks: 2)));
        rig.CaptureAt(TimeSpan.FromSeconds(3));
        rig.Time.At(TimeSpan.FromSeconds(4), () => rig.Cli.Keys.Press('P'));
        rig.CaptureAt(TimeSpan.FromSeconds(5));

        await rig.RunAsync();

        WatchView paused = rig.Sink.Captured[0].View;
        Assert.Equal("1", paused.Metrics[0].Value);
        Assert.Equal("paused 12:00:00", paused.Right);
        Assert.Equal("q quit · p resume · paused", paused.Footer);
        WatchView live = rig.Sink.Captured[1].View;
        Assert.Equal("2", live.Metrics[0].Value);
        Assert.Equal("q quit · p pause · every 5 s", live.Footer);
        Assert.Equal([1L, 2L], rig.Sink.Records.Select(record => record.Clicks).ToArray());
    }

    [Fact]
    public async Task P_does_nothing_in_the_feed()
    {
        using Rig rig = new(panel: false, stopAfter: TimeSpan.FromSeconds(3));
        rig.AnswerStream(KeepOpen);
        rig.Cli.Keys.Press('p');

        WatchEnd end = await rig.RunAsync();

        Assert.Equal(WatchEnd.StopAfter, end);
        Assert.Equal(0, rig.Cli.Keys.Waiting);
    }

    [Fact]
    public async Task Keys_are_not_read_when_the_settings_say_so()
    {
        using Rig rig = new(panel: false, stopAfter: TimeSpan.FromSeconds(3), readKeys: false);
        rig.AnswerStream(KeepOpen);
        rig.Cli.Keys.Press('q');

        WatchEnd end = await rig.RunAsync();

        Assert.Equal(WatchEnd.StopAfter, end);
        Assert.Equal(1, rig.Cli.Keys.Waiting);
    }

    [Fact]
    public async Task Keys_still_waiting_are_dropped_when_the_panel_closes()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(3));
        rig.AnswerStream(KeepOpen);
        rig.Cli.Keys.Press('q');
        rig.Cli.Keys.Press('x');
        rig.Cli.Keys.Press('y');

        WatchEnd end = await rig.RunAsync();

        Assert.Equal(WatchEnd.Quit, end);
        Assert.Equal(0, rig.Cli.Keys.Waiting);
    }

    [Fact]
    public async Task Keys_after_q_are_left_to_the_feed()
    {
        using Rig rig = new(panel: false, stopAfter: TimeSpan.FromSeconds(3));
        rig.AnswerStream(KeepOpen);
        rig.Cli.Keys.Press('q');
        rig.Cli.Keys.Press('x');

        WatchEnd end = await rig.RunAsync();

        Assert.Equal(WatchEnd.Quit, end);
        Assert.Equal(1, rig.Cli.Keys.Waiting);
    }

    [Theory]
    [InlineData("quit")]
    [InlineData("stop-after")]
    [InlineData("failure")]
    [InlineData("cancel")]
    public async Task The_sink_stops_on_every_way_out(string way)
    {
        using Rig rig = new(stopAfter: TimeSpan.FromSeconds(way == "stop-after" ? 1 : 60));
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        switch (way)
        {
            case "quit":
                rig.AnswerStream(KeepOpen);
                rig.Cli.Keys.Press('q');
                break;
            case "failure":
                rig.AnswerStream(Broken, () => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));
                break;
            case "cancel":
                rig.AnswerStream(KeepOpen);
                rig.Time.At(TimeSpan.FromSeconds(1), cancellation.Cancel);
                break;
            default:
                rig.AnswerStream(KeepOpen);
                break;
        }

        try
        {
            await rig.RunAsync(cancellationToken: cancellation.Token);
        }
        catch (Exception ex) when (ex is CliException or OperationCanceledException)
        {
            Assert.True(way is "failure" or "cancel", "The session failed: " + ex.Message);
        }

        Assert.Equal(1, rig.Sink.Starts);
        Assert.Equal(1, rig.Sink.Stops);
        Assert.Equal("stop", rig.Events.Last(item => item is "start" or "stop"));
    }

    // ---------------------------------------------------------------------------------------------
    // Verbose lines, client notices, frames
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Verbose_lines_are_held_until_the_sink_stopped()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(31)) { Args = ["--verbose"] };
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig);

        await rig.RunAsync();

        string[] events = [.. rig.Events];
        int start = Array.IndexOf(events, "start");
        int stop = Array.IndexOf(events, "stop");
        Assert.True(start >= 0 && stop > start, "The sink did not start and stop.");
        Assert.DoesNotContain(events[start..stop], item => item.StartsWith("verbose ", StringComparison.Ordinal));
        Assert.Contains(events[(stop + 1)..], item => item.StartsWith("verbose ", StringComparison.Ordinal) && item.Contains("/api/v1/webhooks", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Verbose_lines_are_written_every_tick_when_asked()
    {
        using Rig rig = new(panel: false, stopAfter: TimeSpan.FromSeconds(31)) { Args = ["--verbose"], WriteVerboseEachTick = true };
        rig.AnswerStream(KeepOpen);
        AnswerAllReads(rig);

        await rig.RunAsync();

        string[] events = [.. rig.Events];
        int start = Array.IndexOf(events, "start");
        int stop = Array.IndexOf(events, "stop");
        Assert.Contains(events[start..stop], item => item.StartsWith("verbose ", StringComparison.Ordinal) && item.Contains("/api/v1/webhooks/deliveries", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_client_notice_shows_for_10_seconds_and_never_over_a_stream_notice()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(30));
        using PushStream first = new(WatchTestData.SnapshotText());
        rig.AnswerStream(() => WatchTestData.StreamAnswer(first), WatchTestData.TooManyStreams);
        const string Wait = "Waiting 3 seconds before trying again (the server's rate limit was reached).";
        rig.Time.At(TimeSpan.FromSeconds(1), () => rig.Log.Notice(Wait));
        rig.CaptureAt(TimeSpan.FromSeconds(5));
        rig.CaptureAt(TimeSpan.FromSeconds(12));
        rig.Time.At(TimeSpan.FromSeconds(20), () => first.Fail(new IOException("The connection broke off.")));
        rig.Time.At(TimeSpan.FromSeconds(25), () => rig.Log.Notice(Wait));
        rig.CaptureAt(TimeSpan.FromSeconds(26));

        await rig.RunAsync();

        Assert.Equal(new WatchNotice(false, Wait, rig.Time.Start + TimeSpan.FromSeconds(11)), rig.Sink.Captured[0].View.Notice);
        Assert.Null(rig.Sink.Captured[1].View.Notice);
        WatchNotice? stream = rig.Sink.Captured[2].View.Notice;
        Assert.NotNull(stream);
        Assert.True(stream.Warning);
        Assert.StartsWith("Too many live statistics streams are open for this workspace.", stream.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_feed_writes_a_client_notice_as_an_information_line()
    {
        using Rig rig = new(panel: false, stopAfter: TimeSpan.FromSeconds(3));
        rig.AnswerStream(KeepOpen);
        rig.Time.At(TimeSpan.FromSeconds(1), () => rig.Log.Notice("Waiting 3 seconds before trying again."));

        await rig.RunAsync();

        Assert.Equal(new WatchNotice(false, "Waiting 3 seconds before trying again.", null), Assert.Single(rig.Sink.Reports));
    }

    [Fact]
    public async Task The_panel_is_drawn_whole_every_30_seconds_and_on_a_resize()
    {
        using Rig rig = new(panel: true, stopAfter: TimeSpan.FromSeconds(65));
        using RecordingWriter writer = new();
        List<TimeSpan> full = [];
        writer.Log = _ =>
        {
            if (writer.Writes[^1].StartsWith(Esc + "[2J", StringComparison.Ordinal))
            {
                full.Add(rig.Time.Elapsed);
            }
        };
        IAnsiConsole console = ConsoleFactory.Create(writer, colors: false);
        console.Profile.Width = 80;
        console.Profile.Height = 24;
        CliEnvironment environment = new(
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["TERM"] = "xterm-256color" },
            OSPlatform.Linux,
            false,
            false,
            false,
            Path.GetTempPath());
        rig.SinkUnderTest = new PanelSink(
            PanelScreen.Create(writer, colors: false, environment),
            console,
            TimeZoneInfo.Utc,
            rig.Time,
            new ManualTerminalSignals(),
            ChartGlyphs.Full);
        rig.AnswerStream(KeepOpen);
        rig.Time.At(TimeSpan.FromSeconds(10), () => console.Profile.Width = 100);

        await rig.RunAsync();

        Assert.Equal(Seconds(0, 10, 40), full.ToArray());
        ScreenBuffer screen = ScreenBuffer.Play(writer.Text);
        Assert.Equal(99, WatchPanel.Cells(screen.Lines[0]));
        Assert.Equal(["?1049h", "?25l", "?25h", "?1049l"], screen.Modes.ToArray());
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    /// <summary>A connection with one snapshot that stays open.</summary>
    private static HttpResponseMessage KeepOpen() =>
        CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(184, 23, 20, 4, 0.0217m)], keepOpen: true);

    /// <summary>A connection with one snapshot that breaks off after it.</summary>
    private static HttpResponseMessage Broken() =>
        CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(184, 23, 20, 4, 0.0217m)], breakAfter: true);

    /// <summary>A 503 without <c>Retry-After</c>.</summary>
    private static HttpResponseMessage Unavailable() =>
        CliHarness.ProblemResponse(HttpStatusCode.ServiceUnavailable, "dependency-unavailable");

    /// <summary>A JSON answer whose body the test releases.</summary>
    private static HttpResponseMessage Json(Stream body)
    {
        StreamContent content = new(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>Answers the four background reads: one active webhook (unless others are given), a delivery, no abuse report, a domain.</summary>
    private static void AnswerAllReads(Rig rig, params JsonObject[] webhooks)
    {
        string listed = WorkspaceFixtures.Webhooks(webhooks.Length == 0 ? [WorkspaceFixtures.WebhookObject()] : webhooks);
        rig.AnswerTimed(
            WorkspaceFixtures.WebhooksPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, listed));
        rig.AnswerTimed(
            WorkspaceFixtures.DeliveriesPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.Deliveries(WorkspaceFixtures.DeliveryObject())));
        rig.AnswerTimed(
            WorkspaceFixtures.AbuseReportsPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.AbuseReports(0)));
        rig.AnswerTimed(
            WorkspaceFixtures.DomainsPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.Domains(WorkspaceFixtures.DomainObject())));
    }

    private static TimeSpan[] Seconds(params int[] seconds) => [.. seconds.Select(value => TimeSpan.FromSeconds(value))];

    /// <summary>
    /// One session against the harness: virtual time, a recording sink (or the sink a test sets), the log of the
    /// diagnostics route and the times of the requests by path.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        private readonly List<string> _events = [];

        private readonly Dictionary<string, List<TimeSpan>> _times = new(StringComparer.Ordinal);

        public Rig(bool panel = false, TimeSpan? stopAfter = null, bool readKeys = true)
        {
            Settings = WatchTestData.Settings(panel: panel, stopAfter: stopAfter, readKeys: readKeys);
            Sink = new RecordingSink(this);
            SinkUnderTest = Sink;
            Log = new WatchLog(line => Event("verbose " + line), line => Event("notice " + line));
        }

        public CliHarness Cli { get; } = new();

        public VirtualTime Time { get; } = new();

        public RecordingSink Sink { get; }

        public IWatchSink SinkUnderTest { get; set; }

        public WatchLog Log { get; }

        public WatchSettings Settings { get; set; }

        public bool WriteVerboseEachTick { get; init; }

        public string[] Args { get; init; } = [];

        public IReadOnlyList<string> Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public void Event(string item)
        {
            lock (_events)
            {
                _events.Add(item);
            }
        }

        public void AnswerStream(params Func<HttpResponseMessage>[] answers) => AnswerTimed(WatchTestData.StreamPath, answers);

        public void AnswerTimed(string path, params Func<HttpResponseMessage>[] answers)
        {
            int next = 0;
            Cli.AnswerWith(
                HttpMethod.Get,
                path,
                _ =>
                {
                    lock (_times)
                    {
                        if (!_times.TryGetValue(path, out List<TimeSpan>? times))
                        {
                            times = [];
                            _times[path] = times;
                        }

                        times.Add(Time.Elapsed);
                    }

                    int index = Interlocked.Increment(ref next) - 1;
                    return answers[Math.Min(index, answers.Length - 1)]();
                });
        }

        public TimeSpan[] TimesOf(string path)
        {
            lock (_times)
            {
                return _times.TryGetValue(path, out List<TimeSpan>? times) ? [.. times] : [];
            }
        }

        public void CaptureAt(TimeSpan at) => Time.At(at, () => Sink.CaptureNext = true);

        /// <summary>
        /// Opens the first connection and runs the session on the thread pool, without the test's synchronization
        /// context, so data a test pushes into a body reaches the session's pump on the pushing thread, before the
        /// virtual clock moves on.
        /// </summary>
        public async Task<WatchEnd> RunAsync(bool seed = true, CancellationToken? cancellationToken = null)
        {
            CancellationToken token = cancellationToken ?? TestContext.Current.CancellationToken;
            if (seed)
            {
                await Cli.SeedSignedInAsync();
            }

            return await Task.Run(() => RunSessionAsync(token), token);
        }

        private async Task<WatchEnd> RunSessionAsync(CancellationToken token)
        {
            CliContext context = Cli.CreateContext(["watch", .. Args]);
            ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, token);
            using IDisposable route = context.RouteDiagnostics(new DiagnosticRoute(Log.Verbose, Log.Notice));
            KyberwareApiClient api = context.CreateApiClient(profile);
            OpenedStream first = await StreamOpener.OpenAsync(api, Settings, Time, TimeSpan.Zero, 1, token);
            StreamEvent? snapshot = await first.Connection.NextAsync();
            Assert.NotNull(snapshot);
            WatchSession session = new(
                Settings,
                api,
                Time,
                Time.DelayAsync,
                Cli.Keys,
                SinkUnderTest,
                Log,
                WriteVerboseEachTick,
                line => Event("verbose " + line));
            return await session.RunAsync(first, snapshot.Value, Time.GetUtcNow(), token);
        }

        public void Dispose() => Cli.Dispose();
    }

    /// <summary>A sink that records what the session gives it.</summary>
    private sealed class RecordingSink(Rig rig) : IWatchSink
    {
        public List<WatchRecord> Records { get; } = [];

        public List<WatchNotice> Reports { get; } = [];

        public List<(TimeSpan At, WatchView View)> Captured { get; } = [];

        public bool CaptureNext { get; set; }

        public WatchNotice? Notice { get; private set; }

        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public void Start()
        {
            Starts++;
            rig.Event("start");
        }

        public void Record(WatchRecord record) => Records.Add(record);

        public void Report(WatchNotice notice)
        {
            Reports.Add(notice);
            rig.Event("report " + notice.Text);
        }

        public void Refresh(WatchState state, WatchSettings settings, DateTimeOffset now)
        {
            Notice = state.Notice;
            if (CaptureNext)
            {
                CaptureNext = false;
                Captured.Add((rig.Time.Elapsed, WatchViewBuilder.Build(state, settings, now, TimeZoneInfo.Utc)));
            }
        }

        public void Stop()
        {
            Stops++;
            rig.Event("stop");
        }
    }
}
