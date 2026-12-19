using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Watch;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// Data of the <c>kyberware watch</c> tests: settings, stream events and their bodies, webhooks, deliveries and
/// readouts. Every server value of the tests is built here or in the shared fixtures.
/// </summary>
internal static class WatchTestData
{
    /// <summary>The server as the bottom line of the panel shows it.</summary>
    public const string ServerName = "kyberware.example.com";

    /// <summary>The workspace's name in the title.</summary>
    public const string WorkspaceName = "Default";

    /// <summary>The URL of the first webhook.</summary>
    public const string WebhookUrl = "https://hooks.example.com/kyberware";

    /// <summary>The URL of the second webhook.</summary>
    public const string OtherWebhookUrl = "https://alerts.example.org/hooks";

    /// <summary>The path of the live statistics stream.</summary>
    public const string StreamPath = AnalyticsApi.Stream;

    /// <summary>The id of the first webhook.</summary>
    public static readonly Guid WebhookId = Guid.Parse("0193a7c2-0000-7000-8000-00000000b001");

    /// <summary>The id of the second webhook.</summary>
    public static readonly Guid OtherWebhookId = Guid.Parse("0193a7c2-0000-7000-8000-00000000b002");

    /// <summary>The id of a webhook no list holds.</summary>
    public static readonly Guid UnknownWebhookId = Guid.Parse("0193a7c2-0000-7000-8000-00000000b0ff");

    /// <summary>The settings of a session; the subtitle is built from the window and the filter.</summary>
    /// <param name="panel">Whether the session draws the panel.</param>
    /// <param name="window">The window; 1 minute by default.</param>
    /// <param name="interval">The interval; 5 seconds by default.</param>
    /// <param name="stopAfter">When the session stops by itself, or <see langword="null"/>.</param>
    /// <param name="filter">The filter; none by default.</param>
    /// <param name="workspace">The workspace's name, or <see langword="null"/>.</param>
    /// <param name="kind">The credential of the session.</param>
    /// <param name="readKeys">Whether keys are read.</param>
    /// <returns>The settings.</returns>
    public static WatchSettings Settings(
        bool panel = true,
        TimeSpan? window = null,
        TimeSpan? interval = null,
        TimeSpan? stopAfter = null,
        AnalyticsFilter? filter = null,
        string? workspace = WorkspaceName,
        CredentialKind kind = CredentialKind.ApiKey,
        bool readKeys = true)
    {
        TimeSpan length = window ?? TimeSpan.FromMinutes(1);
        AnalyticsFilter filters = filter ?? AnalyticsFilter.None;
        return new WatchSettings(
            length,
            interval ?? TimeSpan.FromSeconds(5),
            stopAfter,
            filters,
            WatchTexts.Subtitle(length, filters),
            workspace,
            ServerName,
            kind,
            readKeys,
            panel);
    }

    /// <summary>The numbers of a snapshot.</summary>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="attributed">The attributed installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <param name="rate">The conversion rate.</param>
    /// <returns>The numbers.</returns>
    public static FunnelSummary Summary(long clicks = 184, long installs = 23, long attributed = 20, long conversions = 4, decimal rate = 0.0217m) =>
        new(clicks, installs, attributed, conversions, rate);

    /// <summary>A snapshot event as the reader gives it.</summary>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="attributed">The attributed installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <returns>The event.</returns>
    public static StreamEvent Snapshot(long clicks = 184, long installs = 23, long attributed = 20, long conversions = 4) =>
        new(StreamEventKind.Snapshot, Summary(clicks, installs, attributed, conversions));

    /// <summary>A heartbeat event as the reader gives it.</summary>
    /// <returns>The event.</returns>
    public static StreamEvent Heartbeat() => new(StreamEventKind.Heartbeat, null);

    /// <summary>The text of a snapshot event on the wire.</summary>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="attributed">The attributed installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <returns>The event, ended with a blank line.</returns>
    public static string SnapshotText(long clicks = 184, long installs = 23, long attributed = 20, long conversions = 4) =>
        CliHarness.EventStreamBody([AnalyticsFixtures.SnapshotItem(clicks, installs, attributed, conversions, 0.0217m)]);

    /// <summary>The text of a heartbeat event on the wire.</summary>
    /// <returns>The event, ended with a blank line.</returns>
    public static string HeartbeatText() => CliHarness.EventStreamBody([AnalyticsFixtures.HeartbeatItem()]);

    /// <summary>A 200 event stream answer over a body the test controls.</summary>
    /// <param name="body">The body.</param>
    /// <param name="serverDate">The <c>Date</c> header, or <see langword="null"/>.</param>
    /// <returns>The answer.</returns>
    public static HttpResponseMessage StreamAnswer(Stream body, DateTimeOffset? serverDate = null)
    {
        StreamContent content = new(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = content };
        if (serverDate is DateTimeOffset date)
        {
            response.Headers.Date = date;
        }

        return response;
    }

    /// <summary>The 400 a client clock ahead of the server's gets: a field error under <c>from</c>.</summary>
    /// <param name="serverDate">The <c>Date</c> header, or <see langword="null"/>.</param>
    /// <param name="field">The field the error is listed under.</param>
    /// <returns>The answer.</returns>
    public static HttpResponseMessage WindowRefused(DateTimeOffset? serverDate = null, string field = "from")
    {
        HttpResponseMessage response = CliHarness.ProblemResponse(
            HttpStatusCode.BadRequest,
            "validation-failed",
            "The report parameters are not valid.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = ["The window must start before it ends."] });
        if (serverDate is DateTimeOffset date)
        {
            response.Headers.Date = date;
        }

        return response;
    }

    /// <summary>The 429 of a workspace that has as many open streams as the server allows, without <c>Retry-After</c>.</summary>
    /// <returns>The answer.</returns>
    public static HttpResponseMessage TooManyStreams() =>
        CliHarness.ProblemResponse(
            HttpStatusCode.TooManyRequests,
            "too-many-streams",
            "A tenant may open at most 10 concurrent analytics streams.");

    /// <summary>A webhook.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="active">Whether it is active.</param>
    /// <param name="url">Its URL.</param>
    /// <returns>The webhook.</returns>
    public static WebhookResponse Webhook(Guid id, bool active = true, string url = WebhookUrl) =>
        new()
        {
            Id = id,
            Url = url,
            EventTypes = ["attribution.created"],
            IsActive = active,
            CreatedAt = new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero),
        };

    /// <summary>A delivery.</summary>
    /// <param name="number">A number that makes its id.</param>
    /// <param name="status">Its status as the server sends it.</param>
    /// <param name="createdAt">When it was recorded.</param>
    /// <param name="webhook">Its webhook; the first one by default.</param>
    /// <param name="lastError">The error of its last attempt, or <see langword="null"/>.</param>
    /// <param name="code">The HTTP status of its last attempt, or <see langword="null"/>.</param>
    /// <param name="nextAttemptAt">When it is tried again, or <see langword="null"/>.</param>
    /// <param name="eventType">The event type.</param>
    /// <returns>The delivery.</returns>
    public static WebhookDeliveryResponse Delivery(
        int number,
        string status,
        DateTimeOffset createdAt,
        Guid? webhook = null,
        string? lastError = null,
        int? code = null,
        DateTimeOffset? nextAttemptAt = null,
        string eventType = "attribution.created") =>
        new()
        {
            Id = Guid.Parse("0193a7c2-0000-7000-8000-" + number.ToString("D12", CultureInfo.InvariantCulture)),
            SubscriptionId = webhook ?? WebhookId,
            EventType = eventType,
            Status = status,
            Attempt = 1,
            ResponseCode = code,
            LastError = lastError,
            NextAttemptAt = nextAttemptAt,
            CreatedAt = createdAt,
        };

    /// <summary>A readout of data that was read.</summary>
    /// <typeparam name="T">The data.</typeparam>
    /// <param name="value">The data.</param>
    /// <returns>The readout.</returns>
    public static Readout<T> Read<T>(T value) => new(ReadoutState.Read, value, null);

    /// <summary>A readout the credential may not read (403).</summary>
    /// <typeparam name="T">The data.</typeparam>
    /// <returns>The readout.</returns>
    public static Readout<T> Forbidden<T>() => new(ReadoutState.NotVisible, default, Refusal(403));

    /// <summary>A readout the server does not report (404).</summary>
    /// <typeparam name="T">The data.</typeparam>
    /// <returns>The readout.</returns>
    public static Readout<T> NotReported<T>() => new(ReadoutState.NotVisible, default, Refusal(404));

    /// <summary>A readout that failed (500).</summary>
    /// <typeparam name="T">The data.</typeparam>
    /// <returns>The readout.</returns>
    public static Readout<T> Failed<T>() => new(ReadoutState.Failed, default, Refusal(500));

    /// <summary>A refusal of the server without a problem document.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <returns>The failure.</returns>
    public static KyberwareApiException Refusal(int status) => new("GET", "/api/v1/webhooks", status, null, null);

    /// <summary>The query of a request as name and value pairs, unescaped.</summary>
    /// <param name="uri">The request URI.</param>
    /// <returns>The pairs, sorted by name.</returns>
    public static string[] QueryPairs(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        string query = uri.Query.TrimStart('?');
        if (query.Length == 0)
        {
            return [];
        }

        return
        [
            .. query.Split('&')
                .Select(pair => pair.Split('=', 2))
                .Select(parts => Uri.UnescapeDataString(parts[0]) + "=" + (parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty))
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>The bytes of a text, UTF-8.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The bytes.</returns>
    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
}
