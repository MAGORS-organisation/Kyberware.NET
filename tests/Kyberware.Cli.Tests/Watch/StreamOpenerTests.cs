using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Watch;

namespace Kyberware.Cli.Tests.Watch;

public sealed class StreamOpenerTests
{
    /// <summary>The clock of the harness: 2026-12-01T12:00:00Z.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_query_has_from_and_the_interval_and_never_to()
    {
        using CliHarness cli = new();
        cli.AnswerEventStream(WatchTestData.StreamPath, [AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)]);
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings(panel: false));
        await opened.Connection.DisposeAsync();

        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Equal(["from=2026-12-01T11:59:00Z", "interval_seconds=5"], WatchTestData.QueryPairs(request.Uri));
        Assert.Equal("text/event-stream", request.Headers["Accept"]);
        Assert.False(request.Headers.ContainsKey("Idempotency-Key"));
        Assert.Equal(1, opened.Connection.Number);
        Assert.Equal(Now, opened.Connection.OpenedAt);
        cli.AssertBearerOnEveryRequest();
    }

    [Theory]
    [InlineData(2, "2")]
    [InlineData(5, "5")]
    [InlineData(60, "60")]
    public async Task The_interval_is_sent_in_whole_seconds(int seconds, string sent)
    {
        using CliHarness cli = new();
        cli.AnswerEventStream(WatchTestData.StreamPath, [AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)]);
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings(interval: TimeSpan.FromSeconds(seconds)));
        await opened.Connection.DisposeAsync();

        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Contains("interval_seconds=" + sent, WatchTestData.QueryPairs(request.Uri));
    }

    [Fact]
    public async Task The_window_and_the_clock_difference_set_from()
    {
        using CliHarness cli = new();
        cli.AnswerEventStream(WatchTestData.StreamPath, [AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)]);
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(
            api,
            cli,
            WatchTestData.Settings(window: TimeSpan.FromMinutes(15)),
            skew: TimeSpan.FromSeconds(30));
        await opened.Connection.DisposeAsync();

        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Contains("from=2026-12-01T11:45:30Z", WatchTestData.QueryPairs(request.Uri));
        Assert.Equal(TimeSpan.FromSeconds(30), opened.Skew);
    }

    [Fact]
    public async Task Every_filter_is_sent()
    {
        using CliHarness cli = new();
        cli.AnswerEventStream(WatchTestData.StreamPath, [AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)]);
        KyberwareApiClient api = await ApiAsync(cli);
        AnalyticsFilter filter = new(
            "7319422148110589953",
            Guid.Parse("0193a7c2-0000-7000-8000-00000000c001"),
            "SK",
            "ios",
            IncludeBots: true,
            LinkLabel: "go.example.com/autumn",
            TemplateLabel: "Autumn sale");

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings(filter: filter));
        await opened.Connection.DisposeAsync();

        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Equal(
            [
                "campaign_id=0193a7c2-0000-7000-8000-00000000c001",
                "country=SK",
                "from=2026-12-01T11:59:00Z",
                "include_bots=true",
                "interval_seconds=5",
                "link_id=7319422148110589953",
                "platform=ios",
            ],
            WatchTestData.QueryPairs(request.Uri));
        Assert.DoesNotContain("autumn", request.Uri.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_answer_that_is_not_an_event_stream_is_e5_and_closed()
    {
        using CliHarness cli = new();
        using ScriptedBodyStream body = new(Encoding.UTF8.GetBytes("<html>maintenance</html>"));
        cli.AnswerWith(HttpMethod.Get, WatchTestData.StreamPath, _ => Html(body));
        KyberwareApiClient api = await ApiAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => OpenAsync(api, cli, WatchTestData.Settings()));

        Assert.Equal("The server answered the live statistics request with text/html, not with an event stream.", error.Message);
        Assert.Equal(KyberwareApiClient.ServerAddressHint, error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.True(body.IsDisposed, "The answer was not closed.");
    }

    [Fact]
    public async Task An_answer_without_a_content_type_is_e5_too()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Get,
            WatchTestData.StreamPath,
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) });
        KyberwareApiClient api = await ApiAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => OpenAsync(api, cli, WatchTestData.Settings()));

        Assert.Equal(
            "The server answered the live statistics request with no content type, not with an event stream.",
            error.Message);
    }

    [Fact]
    public async Task A_media_type_with_parameters_and_another_case_is_an_event_stream()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Get,
            WatchTestData.StreamPath,
            _ =>
            {
                HttpResponseMessage response = CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)]);
                response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("Text/Event-Stream; charset=utf-8");
                return response;
            });
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings());
        await opened.Connection.DisposeAsync();

        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    [Fact]
    public async Task A_server_clock_5_minutes_ahead_is_calibrated_with_a_second_request()
    {
        using CliHarness cli = new();
        DateTimeOffset serverNow = Now + TimeSpan.FromMinutes(5);
        cli.AnswerSequence(
            HttpMethod.Get,
            WatchTestData.StreamPath,
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)], serverDate: serverNow),
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(2, 0, 0, 0, 0m)], serverDate: serverNow));
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings());
        StreamEvent? first = await opened.Connection.NextAsync();
        await opened.Connection.DisposeAsync();

        List<CapturedRequest> requests = cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath);
        Assert.Equal(2, requests.Count);
        Assert.Contains("from=2026-12-01T11:59:00Z", WatchTestData.QueryPairs(requests[0].Uri));
        Assert.Contains("from=2026-12-01T12:04:00Z", WatchTestData.QueryPairs(requests[1].Uri));
        Assert.Equal(TimeSpan.FromMinutes(5), opened.Skew);
        Assert.Equal(2, first?.Summary?.Clicks);
    }

    [Theory]
    [InlineData(60, 1)]
    [InlineData(900, 20)]
    public async Task A_difference_within_the_tolerance_needs_one_request(int windowSeconds, int aheadSeconds)
    {
        using CliHarness cli = new();
        cli.AnswerEventStream(
            WatchTestData.StreamPath,
            [AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)],
            serverDate: Now + TimeSpan.FromSeconds(aheadSeconds));
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings(window: TimeSpan.FromSeconds(windowSeconds)));
        await opened.Connection.DisposeAsync();

        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Equal(TimeSpan.FromSeconds(aheadSeconds), opened.Skew);
    }

    [Fact]
    public async Task Without_a_date_one_request_is_made_and_the_difference_stays()
    {
        using CliHarness cli = new();
        cli.AnswerEventStream(WatchTestData.StreamPath, [AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)]);
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings(), skew: TimeSpan.FromSeconds(-7));
        await opened.Connection.DisposeAsync();

        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
        Assert.Equal(TimeSpan.FromSeconds(-7), opened.Skew);
    }

    [Fact]
    public async Task The_calibrated_connection_is_never_calibrated_again()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            WatchTestData.StreamPath,
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)], serverDate: Now + TimeSpan.FromMinutes(5)),
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(2, 0, 0, 0, 0m)], serverDate: Now + TimeSpan.FromMinutes(10)),
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(3, 0, 0, 0, 0m)], serverDate: Now + TimeSpan.FromMinutes(15)));
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings());
        await opened.Connection.DisposeAsync();

        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath).Count);
        Assert.Equal(TimeSpan.FromMinutes(10), opened.Skew);
    }

    [Fact]
    public async Task A_refused_window_with_a_date_behind_the_client_is_calibrated_and_opens()
    {
        using CliHarness cli = new();
        DateTimeOffset serverNow = Now - TimeSpan.FromMinutes(5);
        cli.AnswerSequence(
            HttpMethod.Get,
            WatchTestData.StreamPath,
            () => WatchTestData.WindowRefused(serverNow),
            () => CliHarness.EventStreamResponse([AnalyticsFixtures.SnapshotItem(1, 0, 0, 0, 0m)], serverDate: serverNow));
        KyberwareApiClient api = await ApiAsync(cli);

        OpenedStream opened = await OpenAsync(api, cli, WatchTestData.Settings());
        await opened.Connection.DisposeAsync();

        List<CapturedRequest> requests = cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath);
        Assert.Equal(2, requests.Count);
        Assert.Contains("from=2026-12-01T11:54:00Z", WatchTestData.QueryPairs(requests[1].Uri));
        Assert.Equal(TimeSpan.FromMinutes(-5), opened.Skew);
    }

    [Fact]
    public async Task The_same_refused_window_twice_stands_after_two_requests()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, WatchTestData.StreamPath, _ => WatchTestData.WindowRefused(Now - TimeSpan.FromMinutes(5)));
        KyberwareApiClient api = await ApiAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => OpenAsync(api, cli, WatchTestData.Settings()));

        Assert.Equal(400, error.StatusCode);
        Assert.True(StreamErrors.IsFromError(error));
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refused_window_without_a_date_or_within_the_tolerance_stands_after_one_request(bool withDate)
    {
        using CliHarness cli = new();
        DateTimeOffset? serverDate = withDate ? Now - TimeSpan.FromSeconds(1) : null;
        cli.AnswerWith(HttpMethod.Get, WatchTestData.StreamPath, _ => WatchTestData.WindowRefused(serverDate));
        KyberwareApiClient api = await ApiAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => OpenAsync(api, cli, WatchTestData.Settings()));

        Assert.Equal(400, error.StatusCode);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    [Fact]
    public async Task A_refusal_without_a_from_error_is_not_calibrated()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Get,
            WatchTestData.StreamPath,
            _ => WatchTestData.WindowRefused(Now - TimeSpan.FromMinutes(5), field: "platform"));
        KyberwareApiClient api = await ApiAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => OpenAsync(api, cli, WatchTestData.Settings()));

        Assert.Equal(400, error.StatusCode);
        Assert.False(StreamErrors.IsFromError(error));
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Other_refusals_are_thrown_as_they_are(HttpStatusCode status)
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, WatchTestData.StreamPath, _ => WorkspaceFixtures.StatusResponse(status));
        KyberwareApiClient api = await ApiAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => OpenAsync(api, cli, WatchTestData.Settings()));

        Assert.Equal((int)status, error.StatusCode);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    private static async Task<KyberwareApiClient> ApiAsync(CliHarness cli)
    {
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext("watch");
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        return context.CreateApiClient(profile);
    }

    private static Task<OpenedStream> OpenAsync(KyberwareApiClient api, CliHarness cli, WatchSettings settings, TimeSpan? skew = null) =>
        StreamOpener.OpenAsync(api, settings, cli.Clock, skew ?? TimeSpan.Zero, 1, TestContext.Current.CancellationToken);

    private static HttpResponseMessage Html(Stream body)
    {
        StreamContent content = new(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}
