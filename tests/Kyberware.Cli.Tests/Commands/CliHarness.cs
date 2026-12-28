using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Configuration;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Cli.Tests.Output;
using Kyberware.Domain.Contracts;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// Runs <c>kyberware</c> command lines in process: a temporary configuration directory, an
/// in-memory credential store, a fake server, a scripted prompt, a scripted editor, scripted keys, a
/// fake browser, an optional fake token source, a fixed clock, waits that return at once and captured
/// standard streams.
/// </summary>
internal sealed class CliHarness : IDisposable
{
    /// <summary>The address of the fake server.</summary>
    public const string Server = "https://go.example.test";

    /// <summary>The public prefix of <see cref="ApiKey"/>.</summary>
    public const string KeyPrefix = "AbCd1234";

    /// <summary>The secret part of <see cref="ApiKey"/>; it must never show up in any output.</summary>
    public const string SecretPart = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefg";

    /// <summary>A key of the right shape.</summary>
    public const string ApiKey = "kyberware_" + KeyPrefix + "_" + SecretPart;

    /// <summary>The public prefix of <see cref="OtherApiKey"/>.</summary>
    public const string OtherKeyPrefix = "EfGh5678";

    /// <summary>The secret part of <see cref="OtherApiKey"/>; it must never show up in any output either.</summary>
    public const string OtherSecretPart = "zyxwvutsrqponmlkjihgfedcbaZYXWVUTSRQPONMLKJ";

    /// <summary>A second key of the right shape, for example one issued by another server.</summary>
    public const string OtherApiKey = "kyberware_" + OtherKeyPrefix + "_" + OtherSecretPart;

    /// <summary>The workspace the fake server reports for <c>GET /api/v1/tenants/me</c>.</summary>
    public const string TenantJson = """
        {"id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","slug":"acme","name":"Acme Corp","status":"active","consent_mode":"aggregate_only","created_at":"2026-11-30T10:00:00+00:00"}
        """;

    private readonly ScratchDirectory _scratch = new();
    private readonly StringWriter _stdout = new(CultureInfo.InvariantCulture);
    private readonly StringWriter _stderr = new(CultureInfo.InvariantCulture);
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Method, string Path), Func<HttpRequestMessage, HttpResponseMessage>> _methodRoutes = new();
    private readonly List<StringReader> _contextInputs = [];
    private readonly FakeHttpMessageHandler _handler;
    private readonly HttpClient _http;

    /// <summary>The cancellation <see cref="InterruptAtNextQuestion"/> created, which the harness disposes.</summary>
    private CancellationTokenSource? _interruption;

    public CliHarness()
    {
        _handler = new FakeHttpMessageHandler(Respond);
        _http = new HttpClient(_handler, disposeHandler: false);
        Editor = new FakeEditor(Interrupts);
    }

    /// <summary>
    /// Whether the fake server names its API (<see cref="FakeHttpMessageHandler.NamesItsApi"/>); on by default. Without it,
    /// the server is one from before <c>1.0.0-b1</c>, or no Kyberware server at all.
    /// </summary>
    public bool ServerNamesItsApi
    {
        get => _handler.NamesItsApi;
        set => _handler.NamesItsApi = value;
    }

    /// <summary>Extra environment variables of the next runs.</summary>
    public Dictionary<string, string?> Variables { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether standard input and output count as a terminal (colors stay off unless <see cref="NoColor"/> is cleared).</summary>
    public bool Interactive { get; set; }

    /// <summary>With <see cref="Interactive"/>: the operating system the runs report; a neutral test platform by default.</summary>
    public OSPlatform Platform { get; set; } = OSPlatform.Create("TEST");

    /// <summary>
    /// With <see cref="Interactive"/>: whether standard input counts as redirected while standard output
    /// and standard error stay terminals, as for <c>kyberware watch &lt; file</c>. Without
    /// <see cref="Interactive"/> every stream is redirected anyway.
    /// </summary>
    public bool InputRedirected { get; set; }

    /// <summary>Whether interactive runs get <c>NO_COLOR=1</c>; on by default so output stays plain text.</summary>
    public bool NoColor { get; set; } = true;

    /// <summary>What the next run reads from standard input as text.</summary>
    public string StandardInput { get; set; } = string.Empty;

    /// <summary>What the next run reads from standard input as bytes (a <c>-</c> file argument).</summary>
    public byte[] StdinBytes { get; set; } = [];

    /// <summary>Everything written to standard output as bytes (<c>-o -</c>).</summary>
    public MemoryStream StdoutBytes { get; } = new();

    /// <summary>
    /// Runs once per answer of <see cref="AnswerEventStream"/> and <see cref="AnswerDownload"/>, when a
    /// read first finds the answer's content used up, before the body ends, breaks off or waits; for
    /// example to press Ctrl+C (<see cref="Cancellation"/>) while a download stalls, or a key while a
    /// stream is held open. Read when the body is read, so a test may set it at any time.
    /// </summary>
    public Action? OnBodyEnd { get; set; }

    /// <summary>
    /// When set, standard output as bytes is a closed pipe (<see cref="ClosedPipeStream"/>): every write
    /// throws the exception this creates, for example <c>new IOException("Broken pipe")</c>, and nothing
    /// reaches <see cref="StdoutBytes"/>. <see langword="null"/>, the default, for a working stream.
    /// </summary>
    public Func<IOException>? StdoutBytesFailure { get; set; }

    /// <summary>
    /// When set, every write to standard output as text throws the exception this creates, as for a file on a full disk, and
    /// nothing reaches <see cref="Stdout"/>.
    /// </summary>
    public Func<IOException>? StdoutFailure { get; set; }

    /// <summary>As <see cref="StdoutFailure"/>, for standard error.</summary>
    public Func<IOException>? StderrFailure { get; set; }

    /// <summary>Answers the questions of interactive runs.</summary>
    public ScriptedPrompt Prompt { get; } = new();

    /// <summary>The Ctrl+C gate of the runs; <see cref="Editor"/> presses Ctrl+C through it.</summary>
    public InterruptGate Interrupts { get; } = new();

    /// <summary>The editor every run opens.</summary>
    public FakeEditor Editor { get; }

    /// <summary>The key presses every run reads (<c>CliContext.KeyInput</c>).</summary>
    public ScriptedKeys Keys { get; } = new();

    /// <summary>The browser every run opens addresses in (<c>CliContext.Browser</c>); it opens nothing.</summary>
    public FakeBrowser Browser { get; } = new();

    /// <summary>
    /// The token source of every <c>sign_in: oidc</c> profile of the next runs, whatever its name and
    /// server; <see langword="null"/>, the default, leaves the source to the CLI's own sign-in code.
    /// <see cref="SeedSignedInWithTokensAsync"/> sets one when none is set.
    /// </summary>
    public FakeTokenSource? Tokens { get; set; }

    /// <summary>
    /// Whether the runs find no token source for a <c>sign_in: oidc</c> profile, not even the CLI's own,
    /// as when the session cannot be read; wins over <see cref="Tokens"/>. Off by default.
    /// </summary>
    public bool NoTokenSource { get; set; }

    /// <summary>
    /// Every request for a token source (profile name, its settings and the server), in order, while
    /// <see cref="Tokens"/> or <see cref="NoTokenSource"/> is set.
    /// </summary>
    public List<(string Profile, ProfileSettings Settings, Uri Server)> TokenSourceRequests { get; } = [];

    /// <summary>Every wait the runs asked for; the waits themselves return at once.</summary>
    public List<TimeSpan> Delays { get; } = [];

    /// <summary>
    /// Runs on every wait of the runs once it is recorded in <see cref="Delays"/>, and the wait returns
    /// when its task completes; for example to release a lock a run waits for. <see langword="null"/>,
    /// the default, for waits that return at once.
    /// </summary>
    public Func<TimeSpan, CancellationToken, Task>? OnDelay { get; set; }

    /// <summary>Every private temporary directory the runs created, inside the scratch directory.</summary>
    public List<string> TempDirectories { get; } = [];

    /// <summary>The name of the directory in the scratch directory that holds the private temporary directories; <c>tmp</c> unless a test sets another.</summary>
    public string TempParentName { get; set; } = "tmp";

    /// <summary>
    /// The failure creating a private temporary directory throws, as a missing or full temporary
    /// volume would; <see langword="null"/>, the default, to create it.
    /// </summary>
    public Exception? TempDirectoryFailure { get; set; }

    /// <summary>The fixed clock of every environment the harness builds.</summary>
    public FixedTimeProvider Clock { get; } = new();

    /// <summary>The current instant of the runs; 2026-12-01T12:00:00Z unless a test sets another.</summary>
    public DateTimeOffset Now
    {
        get => Clock.Now;
        set => Clock.Now = value;
    }

    /// <summary>The local time zone of the runs; UTC unless a test sets another.</summary>
    public TimeZoneInfo LocalTimeZone
    {
        get => Clock.Zone;
        set => Clock.Zone = value;
    }

    /// <summary>
    /// Cancels the runs as Ctrl+C does once it is cancelled; <see langword="null"/>, the default, for
    /// runs that only end with the test.
    /// </summary>
    public CancellationTokenSource? Cancellation { get; set; }

    /// <summary>
    /// The credential store of each <c>credential_store</c> kind; by default one in-memory store per
    /// kind. A kind that is not in the map gets the store the real factory builds.
    /// </summary>
    public Dictionary<string, ICredentialStore> StoresByKind { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [CredentialStoreFactory.KeyringKind] = new InMemoryCredentialStore(),
        [CredentialStoreFactory.FileKind] = new InMemoryCredentialStore(),
    };

    /// <summary>The store of the <c>keyring</c> kind, which profiles use unless they say otherwise.</summary>
    public InMemoryCredentialStore Store => (InMemoryCredentialStore)StoresByKind[CredentialStoreFactory.KeyringKind];

    /// <summary>The store of the <c>file</c> kind, while it is the in-memory default.</summary>
    public InMemoryCredentialStore FileStore => (InMemoryCredentialStore)StoresByKind[CredentialStoreFactory.FileKind];

    /// <summary>The configuration directory of the runs.</summary>
    public string ConfigDirectory => _scratch.ConfigDirectory;

    /// <summary>The scratch directory of the test; files written with <see cref="WriteFile(string, string)"/> go here.</summary>
    public string ScratchPath => _scratch.FullPath;

    /// <summary>The <c>credential_store</c> kinds the commands asked for, in order.</summary>
    public List<string> RequestedStoreKinds { get; } = [];

    /// <summary>
    /// Runs each time a command asks for the store of a <c>credential_store</c> kind, with that kind,
    /// once it is recorded in <see cref="RequestedStoreKinds"/> and before the store is handed over; for
    /// example to take a profile's refresh lock at that step of a run. <see langword="null"/>, the
    /// default, for nothing.
    /// </summary>
    public Action<string>? OnStoreRequest { get; set; }

    /// <summary>The requests the fake server received.</summary>
    public List<CapturedRequest> Requests => _handler.Requests;

    /// <summary>Everything written to standard output.</summary>
    public string Stdout => _stdout.ToString();

    /// <summary>Everything written to standard error.</summary>
    public string Stderr => _stderr.ToString();

    /// <summary>Standard output as lines without trailing spaces.</summary>
    public string[] StdoutLines => OutputCapture.Lines(Stdout);

    /// <summary>Standard error as lines without trailing spaces.</summary>
    public string[] StderrLines => OutputCapture.Lines(Stderr);

    /// <summary>Whether <c>config.json</c> exists.</summary>
    public bool ConfigExists => File.Exists(Path.Combine(_scratch.ConfigDirectory, ConfigStore.FileName));

    /// <summary>A JSON answer.</summary>
    public static HttpResponseMessage JsonResponse(HttpStatusCode status, string json, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, mediaType) };

    /// <summary>
    /// A Kyberware problem document. <paramref name="type"/> is a full problem type URI or its last
    /// segment, for example <c>write-conflict</c>.
    /// </summary>
    public static HttpResponseMessage ProblemResponse(
        HttpStatusCode status,
        string type,
        string? detail = null,
        IReadOnlyDictionary<string, string[]>? errors = null,
        TimeSpan? retryAfter = null,
        string? reason = null)
    {
        JsonObject problem = new()
        {
            ["type"] = type.StartsWith("http", StringComparison.Ordinal) ? type : ProblemCodes.Base + type,
            ["title"] = string.Create(CultureInfo.InvariantCulture, $"{status}"),
            ["status"] = (int)status,
            ["trace_id"] = "00-trace",
        };
        if (detail is not null)
        {
            problem["detail"] = detail;
        }

        if (errors is not null)
        {
            JsonObject members = new();
            foreach (KeyValuePair<string, string[]> error in errors)
            {
                members[error.Key] = new JsonArray(error.Value.Select(message => (JsonNode?)JsonValue.Create(message)).ToArray());
            }

            problem["errors"] = members;
        }

        if (reason is not null)
        {
            problem["reason"] = reason;
        }

        HttpResponseMessage response = JsonResponse(status, problem.ToJsonString(), "application/problem+json");
        if (retryAfter is TimeSpan wait)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        }

        return response;
    }

    /// <summary>
    /// A 200 <c>application/x-ndjson</c> answer with one line per item; with <paramref name="breakAfter"/>
    /// the connection breaks off after the lines instead of ending.
    /// </summary>
    public static HttpResponseMessage NdjsonResponse(IEnumerable<string> lines, bool breakAfter = false)
    {
        string text = string.Concat(lines.Select(line => line + "\n"));
        StreamContent content = new(new BreakingStream(Encoding.UTF8.GetBytes(text), breakAfter));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>
    /// The text of a Server-Sent Events body: per event <c>event: &lt;Event&gt;</c>, one
    /// <c>data: &lt;line&gt;</c> per line of its data (empty data gives <c>data: </c>) and a blank line,
    /// every line ended with LF.
    /// </summary>
    /// <param name="events">The events, in order.</param>
    /// <returns>The text.</returns>
    public static string EventStreamBody(IEnumerable<(string Event, string Data)> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        StringBuilder body = new();
        foreach ((string type, string data) in events)
        {
            body.Append("event: ").Append(type).Append('\n');
            foreach (string line in data.Split('\n'))
            {
                body.Append("data: ").Append(line).Append('\n');
            }

            body.Append('\n');
        }

        return body.ToString();
    }

    /// <summary>
    /// A 200 Server-Sent Events answer (<see cref="EventStreamBody"/>, UTF-8, readable synchronously),
    /// as <c>GET /api/v1/analytics/stream</c> gives it.
    /// </summary>
    /// <param name="events">The events, in order.</param>
    /// <param name="keepOpen">
    /// Whether the connection stays open after the events: a read then waits until its token is
    /// cancelled (<see cref="OperationCanceledException"/>) or the body is disposed (the end).
    /// </param>
    /// <param name="breakAfter">Whether the connection breaks off after the events: a read then throws <see cref="IOException"/>.</param>
    /// <param name="serverDate">The <c>Date</c> header of the answer, or <see langword="null"/> for none.</param>
    /// <param name="mediaType">The <c>Content-Type</c>; another one stands for a server that does not stream.</param>
    /// <param name="onEnd">
    /// Runs once when a read first finds the events used up (<see cref="ScriptedBodyStream.OnEnd"/>), or
    /// <see langword="null"/>.
    /// </param>
    /// <returns>The answer; a new one for every call.</returns>
    public static HttpResponseMessage EventStreamResponse(
        IEnumerable<(string Event, string Data)> events,
        bool keepOpen = false,
        bool breakAfter = false,
        DateTimeOffset? serverDate = null,
        string mediaType = "text/event-stream",
        Action? onEnd = null)
    {
        Assert.False(keepOpen && breakAfter, "An event stream either stays open or breaks off after its events, not both.");

        byte[] body = Encoding.UTF8.GetBytes(EventStreamBody(events));
        Func<Exception>? failure = breakAfter ? () => new IOException("The connection broke off.") : null;
        StreamContent content = new(new ScriptedBodyStream(body, failure, keepOpen) { OnEnd = onEnd });
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = content };
        if (serverDate is DateTimeOffset date)
        {
            response.Headers.Date = date;
        }

        return response;
    }

    /// <summary>
    /// A 200 download whose body is streamed, without a <c>Content-Length</c>, as the server streams its
    /// exports and reports.
    /// </summary>
    /// <param name="body">The bytes of the whole body.</param>
    /// <param name="mediaType">The <c>Content-Type</c>, for example <c>application/zip</c>.</param>
    /// <param name="fileName">
    /// The name the server suggests in <c>Content-Disposition</c> (<c>attachment</c> with <c>filename</c>
    /// and <c>filename*</c>, as ASP.NET Core writes them), or <see langword="null"/> for none.
    /// </param>
    /// <param name="stallAfter">
    /// After this many bytes no more data arrives: a read then waits until its token is cancelled or the
    /// body is disposed; <see langword="null"/> for the whole body.
    /// </param>
    /// <param name="breakAfter">
    /// After this many bytes the connection breaks off: a read then throws
    /// <see cref="HttpIOException"/> with <see cref="HttpRequestError.ResponseEnded"/>; <see langword="null"/>
    /// for the whole body.
    /// </param>
    /// <param name="onEnd">
    /// Runs once when a read first finds the bytes sent used up, before the body ends, breaks off or
    /// stalls (<see cref="ScriptedBodyStream.OnEnd"/>), or <see langword="null"/>.
    /// </param>
    /// <returns>The answer; a new one for every call.</returns>
    public static HttpResponseMessage DownloadResponse(
        byte[] body,
        string mediaType,
        string? fileName = null,
        int? stallAfter = null,
        int? breakAfter = null,
        Action? onEnd = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        Assert.False(stallAfter is not null && breakAfter is not null, "A download either stalls or breaks off, not both.");

        int? cut = stallAfter ?? breakAfter;
        byte[] sent = cut is int length ? body[..Math.Clamp(length, 0, body.Length)] : body;
        Func<Exception>? failure = breakAfter is not null
            ? () => new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.")
            : null;
        StreamContent content = new(new ScriptedBodyStream(sent, failure, holdOpen: stallAfter is not null) { OnEnd = onEnd });
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
        if (fileName is not null)
        {
            // As ASP.NET Core's SetHttpFileName: an ASCII fallback in filename, the name itself in filename*.
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = AsciiFileName(fileName),
                FileNameStar = fileName,
            };
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>Answers a path with a JSON body.</summary>
    public void Answer(string path, HttpStatusCode status, string json) =>
        _routes[path] = () => JsonResponse(status, json, (int)status < 300 ? "application/json" : "application/problem+json");

    /// <summary>Answers one method on a path; method routes win over path routes.</summary>
    public void Answer(HttpMethod method, string path, HttpStatusCode status, string body, string mediaType = "application/json") =>
        _methodRoutes[(method.Method, path)] = _ => JsonResponse(status, body, mediaType);

    /// <summary>Answers one method on a path with the answers in order; the last one repeats.</summary>
    public void AnswerSequence(HttpMethod method, string path, params Func<HttpResponseMessage>[] answers)
    {
        Assert.NotEmpty(answers);
        int next = 0;
        _methodRoutes[(method.Method, path)] = _ =>
        {
            // Atomic, so concurrent requests (the background reads of watch) each take their own answer.
            int index = Interlocked.Increment(ref next) - 1;
            Func<HttpResponseMessage> answer = answers[Math.Min(index, answers.Length - 1)];
            return answer();
        };
    }

    /// <summary>
    /// One page of a list, as the server cuts it: at most <c>limit</c> items and at most <paramref name="pageSize"/>, with
    /// a <c>next_cursor</c> while there are more. A <c>limit</c> that the server would refuse and a cursor that is not from
    /// this list fail the test.
    /// </summary>
    /// <param name="request">The request for the page.</param>
    /// <param name="items">The items of the whole list.</param>
    /// <param name="pageSize">The most items of a page, for a second page without 200 items on the first.</param>
    public static HttpResponseMessage PageResponse(HttpRequestMessage request, IReadOnlyList<JsonObject> items, int pageSize = PageLimits.Max)
    {
        Uri uri = request.RequestUri!;
        Dictionary<string, string> query = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]), StringComparer.Ordinal);
        int limit = int.Parse(query.GetValueOrDefault("limit", "50"), CultureInfo.InvariantCulture);
        Assert.InRange(limit, 1, PageLimits.Max);

        string mark = uri.AbsolutePath + "#";
        int start = 0;
        if (query.TryGetValue("cursor", out string? cursor))
        {
            Assert.StartsWith(mark, cursor, StringComparison.Ordinal);
            start = int.Parse(cursor[mark.Length..], CultureInfo.InvariantCulture);
        }

        int end = Math.Min(items.Count, start + Math.Min(limit, pageSize));
        string page = string.Join(',', items.Take(start..end).Select(item => item.ToJsonString()));
        string next = end < items.Count ? ",\"next_cursor\":\"" + mark + end.ToString(CultureInfo.InvariantCulture) + "\"" : string.Empty;
        return JsonResponse(HttpStatusCode.OK, "{\"items\":[" + page + "]" + next + "}");
    }

    /// <summary>Answers <c>GET</c> on a list page by page (<see cref="PageResponse"/>).</summary>
    public void AnswerPages(string path, IReadOnlyList<JsonObject> items, int pageSize = PageLimits.Max) =>
        AnswerWith(HttpMethod.Get, path, request => PageResponse(request, items, pageSize));

    /// <summary>Answers one method on a path with a function of the request.</summary>
    public void AnswerWith(HttpMethod method, string path, Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        _methodRoutes[(method.Method, path)] = respond;

    /// <summary>Answers a path with a body of any media type, for example a web page.</summary>
    public void AnswerText(string path, HttpStatusCode status, string body, string mediaType) =>
        _routes[path] = () => JsonResponse(status, body, mediaType);

    /// <summary>
    /// Answers a path with a Server-Sent Events stream (<see cref="EventStreamResponse"/>), a new answer
    /// with the same events for every request. A path route, so <see cref="OnRequest(string, Action)"/>
    /// works on it.
    /// </summary>
    /// <param name="path">The path, for example the analytics stream.</param>
    /// <param name="events">The events of every answer, in order.</param>
    /// <param name="keepOpen">Whether each connection stays open after the events until cancelled or disposed.</param>
    /// <param name="breakAfter">Whether each connection breaks off after the events.</param>
    /// <param name="serverDate">The <c>Date</c> header of every answer, or <see langword="null"/> for none.</param>
    public void AnswerEventStream(
        string path,
        IEnumerable<(string Event, string Data)> events,
        bool keepOpen = false,
        bool breakAfter = false,
        DateTimeOffset? serverDate = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        (string Event, string Data)[] all = events.ToArray();
        _routes[path] = () => EventStreamResponse(all, keepOpen, breakAfter, serverDate, onEnd: () => OnBodyEnd?.Invoke());
    }

    /// <summary>
    /// Answers a path with a streamed download (<see cref="DownloadResponse"/>), a new answer for every
    /// request. A path route, so <see cref="OnRequest(string, Action)"/> works on it.
    /// </summary>
    /// <param name="path">The path, for example the workspace export.</param>
    /// <param name="body">The bytes of the whole body.</param>
    /// <param name="mediaType">The <c>Content-Type</c>.</param>
    /// <param name="fileName">The name suggested in <c>Content-Disposition</c>, or <see langword="null"/> for none.</param>
    /// <param name="stallAfter">After this many bytes no more data arrives, or <see langword="null"/>.</param>
    /// <param name="breakAfter">After this many bytes the connection breaks off, or <see langword="null"/>.</param>
    public void AnswerDownload(
        string path,
        byte[] body,
        string mediaType,
        string? fileName = null,
        int? stallAfter = null,
        int? breakAfter = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        Assert.False(stallAfter is not null && breakAfter is not null, "A download either stalls or breaks off, not both.");
        _routes[path] = () => DownloadResponse(body, mediaType, fileName, stallAfter, breakAfter, () => OnBodyEnd?.Invoke());
    }

    /// <summary>
    /// Answers a path with a problem document whose type is not one of Kyberware, as a proxy in front of the server does for
    /// 401 and 403.
    /// </summary>
    public void AnswerStatus(string path, HttpStatusCode status) =>
        Answer(
            path,
            status,
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"type":"https://tools.ietf.org/html/rfc9110","title":"{{status}}","status":{{(int)status}},"trace_id":"00-trace"}"""));

    /// <summary>Answers <c>GET /api/v1/tenants/me</c> with <see cref="TenantJson"/>.</summary>
    public void AnswerTenant() => Answer(AuthCommands.TenantPath, HttpStatusCode.OK, TenantJson);

    /// <summary>Answers <c>GET /api/v1/api-keys</c> with a list that holds <see cref="ApiKey"/> and one other key.</summary>
    public void AnswerKeys(string role, params string[] scopes)
    {
        string scopeList = string.Join(",", scopes.Select(scope => "\"" + scope + "\""));
        string json = $$"""
            {"items":[
              {"id":"11111111-1111-1111-1111-111111111111","name":"other","prefix":"ZzZz9999","role":"viewer","scopes":[],"created_at":"2026-11-01T10:00:00+00:00"},
              {"id":"22222222-2222-2222-2222-222222222222","name":"ci-deploy","prefix":"{{KeyPrefix}}","role":"{{role}}","scopes":[{{scopeList}}],"created_at":"2026-11-02T10:00:00+00:00"}
            ]}
            """;
        Answer(AuthCommands.ApiKeysPath, HttpStatusCode.OK, json);
    }

    /// <summary>Answers <c>GET /api/v1/api-keys</c> with a list that does not hold <see cref="ApiKey"/>, as for a revoked key.</summary>
    public void AnswerKeysWithoutThisKey() =>
        Answer(
            AuthCommands.ApiKeysPath,
            HttpStatusCode.OK,
            """
            {"items":[
              {"id":"11111111-1111-1111-1111-111111111111","name":"other","prefix":"ZzZz9999","role":"viewer","scopes":[],"created_at":"2026-11-01T10:00:00+00:00"}
            ]}
            """);

    /// <summary>Runs an action whenever a path is requested, then answers it as configured.</summary>
    public void OnRequest(string path, Action action)
    {
        Func<HttpResponseMessage> respond = _routes[path];
        _routes[path] = () =>
        {
            action();
            return respond();
        };
    }

    /// <summary>
    /// Runs an action whenever one method on a path is requested, then answers it as configured; for the
    /// method routes of <see cref="Answer(HttpMethod, string, HttpStatusCode, string, string)"/>,
    /// <see cref="AnswerSequence"/> and <see cref="AnswerWith"/>.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="path">The path.</param>
    /// <param name="action">The action, for example pressing a key or Ctrl+C while the command runs.</param>
    public void OnRequest(HttpMethod method, string path, Action action)
    {
        ArgumentNullException.ThrowIfNull(method);
        Func<HttpRequestMessage, HttpResponseMessage> respond = _methodRoutes[(method.Method, path)];
        _methodRoutes[(method.Method, path)] = request =>
        {
            action();
            return respond(request);
        };
    }

    /// <summary>The requests with a method and a path, in order.</summary>
    public List<CapturedRequest> RequestsTo(HttpMethod method, string path) =>
        Requests.Where(request => request.Method == method && string.Equals(request.Uri.AbsolutePath, path, StringComparison.Ordinal)).ToList();

    /// <summary>
    /// Runs one command line and returns its exit code. A request that the management API does not have fails the test
    /// (<see cref="ApiDocument"/>).
    /// </summary>
    public async Task<int> RunAsync(params string[] args)
    {
        using StringReader stdin = new(StandardInput);
        CliServices services = CreateServices(stdin);

        using CancellationTokenSource run = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken,
            Cancellation?.Token ?? CancellationToken.None);
        int exitCode = await CliApplication.RunAsync(args, services, run.Token);

        // Locked, as in the handler: a background read of watch can still be there.
        CapturedRequest[] sent;
        lock (Requests)
        {
            sent = [.. Requests];
        }

        ApiDocument.AssertHas(sent);
        return exitCode;
    }

    /// <summary>
    /// A context as a command action builds it, from a command line parsed against the whole tree,
    /// for testing helpers that take a <see cref="CliContext"/>. Its output goes to the captured streams.
    /// </summary>
    public CliContext CreateContext(params string[] args)
    {
        StringReader stdin = new(StandardInput);
        _contextInputs.Add(stdin);
        CliServices services = CreateServices(stdin);
        ParseResult parse = CliApplication.CreateRootCommand(services).Parse(args);
        return new CliContext(services, parse);
    }

    /// <summary>Forgets the output of earlier runs.</summary>
    public void ClearOutput()
    {
        _stdout.GetStringBuilder().Clear();
        _stderr.GetStringBuilder().Clear();
    }

    /// <summary>The environment of the next run.</summary>
    public CliEnvironment CreateEnvironment()
    {
        if (!Interactive)
        {
            return _scratch.CreateEnvironment(variables: Variables, clock: Clock);
        }

        Dictionary<string, string?> all = new(Variables, StringComparer.Ordinal)
        {
            [CliEnvironment.ConfigDirectoryVariable] = _scratch.ConfigDirectory,
        };
        if (NoColor)
        {
            all[CliEnvironment.NoColorVariable] = "1";
        }
        return new CliEnvironment(
            all,
            Platform,
            isInputRedirected: InputRedirected,
            isOutputRedirected: false,
            isErrorRedirected: false,
            homeDirectory: _scratch.FullPath,
            clock: Clock);
    }

    /// <summary>Reads <c>config.json</c>.</summary>
    public Task<CliConfig> LoadConfigAsync() =>
        new ConfigStore(CreateEnvironment()).LoadAsync(TestContext.Current.CancellationToken);

    /// <summary>Writes a profile into <c>config.json</c> and, unless told otherwise, its key into the store.</summary>
    public async Task SeedProfileAsync(
        string name,
        string server = Server,
        bool withKey = true,
        bool current = true,
        string? role = null,
        IReadOnlyList<string>? scopes = null)
    {
        ConfigStore store = new(CreateEnvironment());
        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);
        config.Profiles[name] = new ProfileSettings
        {
            Server = server,
            KeyPrefix = withKey ? KeyPrefix : null,
            Role = role,
            Scopes = scopes,
            WorkspaceSlug = "acme",
        };
        if (current)
        {
            config.CurrentProfile = name;
        }

        await store.SaveAsync(config, TestContext.Current.CancellationToken);
        if (withKey)
        {
            await Store.SaveAsync(name, ApiKey, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Signs the default profile in to <see cref="Server"/> with <see cref="ApiKey"/>.</summary>
    public Task SeedSignedInAsync() => SeedProfileAsync(ProfileNames.Default);

    /// <summary>
    /// Signs a profile in with single sign-on: writes it into <c>config.json</c> with
    /// <c>sign_in: oidc</c> and no key (nothing goes into a credential store) and makes it the current
    /// profile. The runs then send the tokens of <see cref="Tokens"/>, which is set to a fresh
    /// <see cref="FakeTokenSource"/> when the test set none.
    /// </summary>
    /// <param name="name">The profile name; the default profile unless a test needs another.</param>
    /// <param name="server">The server the profile signed in to.</param>
    /// <param name="role">The role recorded for the profile, or <see langword="null"/> for none.</param>
    /// <returns>A task that completes when the configuration is saved.</returns>
    public async Task SeedSignedInWithTokensAsync(string name = ProfileNames.Default, string server = Server, string? role = null)
    {
        Tokens ??= new FakeTokenSource();

        ConfigStore store = new(CreateEnvironment());
        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);
        config.Profiles[name] = new ProfileSettings
        {
            Server = server,
            SignIn = ProfileSettings.OidcSignIn,
            Role = role,
            WorkspaceSlug = "acme",
        };
        config.CurrentProfile = name;
        await store.SaveAsync(config, TestContext.Current.CancellationToken);
    }

    /// <summary>Writes a text file (UTF-8 without a byte order mark) into the scratch directory and returns its full path.</summary>
    public string WriteFile(string name, string text) =>
        WriteFile(name, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));

    /// <summary>Writes a file into the scratch directory and returns its full path.</summary>
    public string WriteFile(string name, byte[] bytes)
    {
        string path = Path.Combine(_scratch.FullPath, name);
        string? directory = Path.GetDirectoryName(path);
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>The value of a label/value row on standard output, for example the role of <c>whoami</c>.</summary>
    public string? DetailValue(string label)
    {
        string? line = StdoutLines.FirstOrDefault(candidate => candidate.StartsWith(label + "  ", StringComparison.Ordinal));
        return line?[label.Length..].Trim();
    }

    /// <summary>
    /// Fails without printing the secret when any output, request URI or request body carries the secret
    /// part of <see cref="ApiKey"/>, <see cref="OtherApiKey"/>, <see cref="FakeTokenSource.AccessToken"/> or
    /// <see cref="FakeTokenSource.RenewedAccessToken"/>.
    /// </summary>
    public void AssertNoSecretLeaked()
    {
        string[] secrets =
        [
            SecretPart,
            OtherSecretPart,
            TokenSecret(FakeTokenSource.AccessToken),
            TokenSecret(FakeTokenSource.RenewedAccessToken),
        ];
        foreach (string secret in secrets)
        {
            bool leaked = Stdout.Contains(secret, StringComparison.OrdinalIgnoreCase)
                || Stderr.Contains(secret, StringComparison.OrdinalIgnoreCase)
                || Requests.Any(request => request.Uri.OriginalString.Contains(secret, StringComparison.OrdinalIgnoreCase)
                    || (request.Body?.Contains(secret, StringComparison.Ordinal) ?? false));
            Assert.False(leaked, "A credential shows up in the output or in a request outside the Authorization header.");
        }
    }

    /// <summary>Whether any request carried a key in any header.</summary>
    public bool AnyRequestCarried(string key) =>
        Requests.Any(request => request.Headers.Values.Any(value => value.Contains(key, StringComparison.Ordinal)));

    /// <summary>
    /// Fails without printing a credential unless every request carried one of the accepted credentials
    /// as a bearer token, and no <c>X-Api-Key</c>.
    /// </summary>
    /// <param name="accepted">
    /// The credentials a request may carry, for example <see cref="FakeTokenSource.AccessToken"/> and
    /// <see cref="FakeTokenSource.RenewedAccessToken"/> around a renewal; none for <see cref="ApiKey"/>.
    /// </param>
    public void AssertBearerOnEveryRequest(params string[] accepted)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        string[] credentials = accepted.Length == 0 ? [ApiKey] : accepted;
        string[] bearers = credentials.Select(credential => "Bearer " + credential).ToArray();

        Assert.NotEmpty(Requests);
        bool all = Requests.All(request =>
            request.Headers.TryGetValue("Authorization", out string? value)
            && bearers.Contains(value, StringComparer.Ordinal)
            && !request.Headers.ContainsKey("X-Api-Key"));
        Assert.True(all, "A request did not carry an accepted credential as its only credential, a bearer token.");
    }

    /// <summary>
    /// Presses Ctrl+C at the next question of the next run: call it before <see cref="RunAsync"/>. The
    /// question is recorded, <see cref="Cancellation"/> (created when the test set none) is cancelled,
    /// which cancels the run through its linked token, and the question throws
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    public void InterruptAtNextQuestion()
    {
        if (Cancellation is null)
        {
            _interruption = new CancellationTokenSource();
            Cancellation = _interruption;
        }

        Prompt.OnNextQuestion = Cancellation.Cancel;
    }

    /// <summary>
    /// Fails, without printing the secret, unless a newly created secret was shown exactly once on
    /// standard output (the table line or the document of a machine format) and nowhere else: not on
    /// standard error, not in a file of the configuration directory, not in an in-memory credential
    /// store and not in a request.
    /// </summary>
    public void AssertSecretShownOnce(string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);

        bool once = Occurrences(Stdout, secret) == 1;
        Assert.True(once, "The new secret is not shown exactly once on standard output.");
        Assert.False(Stderr.Contains(secret, StringComparison.Ordinal), "The new secret shows up on standard error.");

        if (Directory.Exists(ConfigDirectory))
        {
            foreach (string file in Directory.EnumerateFiles(ConfigDirectory, "*", SearchOption.AllDirectories))
            {
                Assert.False(
                    File.ReadAllText(file).Contains(secret, StringComparison.Ordinal),
                    "The new secret shows up in a file of the configuration directory.");
            }
        }

        foreach (InMemoryCredentialStore store in StoresByKind.Values.OfType<InMemoryCredentialStore>())
        {
            bool stored = StoredSecrets(store).Any(value => value.Contains(secret, StringComparison.Ordinal));
            Assert.False(stored, "The new secret shows up in a credential store.");
        }

        bool sent = Requests.Any(request => request.Uri.OriginalString.Contains(secret, StringComparison.Ordinal)
            || (request.Body?.Contains(secret, StringComparison.Ordinal) ?? false)
            || request.Headers.Values.Any(value => value.Contains(secret, StringComparison.Ordinal)));
        Assert.False(sent, "The new secret shows up in a request.");
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
        _stdout.Dispose();
        _stderr.Dispose();
        StdoutBytes.Dispose();
        foreach (StringReader input in _contextInputs)
        {
            input.Dispose();
        }

        _interruption?.Dispose();
        _scratch.Dispose();
    }

    /// <summary>The secret part of a JWT-shaped token: everything after its header, which every unsigned token shares.</summary>
    private static string TokenSecret(string token) => token[(token.IndexOf('.', StringComparison.Ordinal) + 1)..];

    /// <summary>
    /// The <c>filename</c> fallback of a suggested name, as ASP.NET Core writes it next to
    /// <c>filename*</c>: characters outside printable ASCII, quotes and backslashes become <c>_</c>.
    /// </summary>
    private static string AsciiFileName(string name) =>
        new(name.Select(character => character is < ' ' or > '~' or '"' or '\\' ? '_' : character).ToArray());

    /// <summary>How often a text holds a value, counting overlapping matches once.</summary>
    private static int Occurrences(string text, string value)
    {
        int count = 0;
        int index = text.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }

        return count;
    }

    /// <summary>Every credential an in-memory store holds; the store has no listing of its own.</summary>
    private static List<string> StoredSecrets(InMemoryCredentialStore store)
    {
        FieldInfo? field = typeof(InMemoryCredentialStore).GetField("_secrets", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        IEnumerable<KeyValuePair<string, string>> secrets =
            Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, string>>>(field.GetValue(store));
        return secrets.Select(pair => pair.Value).ToList();
    }

    /// <summary>The services of one run, over the harness's fakes.</summary>
    private CliServices CreateServices(TextReader stdin) =>
        new()
        {
            Environment = CreateEnvironment(),
            Stdout = StdoutFailure is null ? _stdout : new StreamWriter(new ClosedPipeStream(StdoutFailure)) { AutoFlush = true },
            Stderr = StderrFailure is null ? _stderr : new StreamWriter(new ClosedPipeStream(StderrFailure)) { AutoFlush = true },
            Stdin = stdin,
            HttpClients = () => _http,
            CredentialStores = kind =>
            {
                RequestedStoreKinds.Add(kind);
                OnStoreRequest?.Invoke(kind);
                return StoresByKind.TryGetValue(kind, out ICredentialStore? store)
                    ? store
                    : CredentialStoreFactory.Create(CreateEnvironment(), kind);
            },
            Prompts = console => Prompt.On(StreamOf(console)),
            StandardOutputStream = () => StdoutBytesFailure is { } failure
                ? new ClosedPipeStream(failure)
                : new KeepOpenStream(StdoutBytes),
            StandardInputStream = () => new MemoryStream(StdinBytes, writable: false),
            Editors = _ => Editor,
            Delay = (wait, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Locked: the background reads of watch wait on other threads.
                lock (Delays)
                {
                    Delays.Add(wait);
                }

                return OnDelay is { } onDelay ? onDelay(wait, cancellationToken) : Task.CompletedTask;
            },
            CreateTempDirectory = CreateTempDirectory,
            Interrupts = Interrupts,
            KeyInput = () => Keys,
            Browsers = _ => Browser,
            TokenSources = CreateTokenSources(),
        };

    /// <summary>
    /// The token sources of one run: <see langword="null"/>, so the CLI builds its own, unless
    /// <see cref="NoTokenSource"/> or <see cref="Tokens"/> is set; then every request is recorded in
    /// <see cref="TokenSourceRequests"/> and answered with no source or with <see cref="Tokens"/>.
    /// </summary>
    private Func<string, ProfileSettings, Uri, IAccessTokenSource?>? CreateTokenSources()
    {
        if (!NoTokenSource && Tokens is null)
        {
            return null;
        }

        IAccessTokenSource? source = NoTokenSource ? null : Tokens;
        return (profile, settings, server) =>
        {
            lock (TokenSourceRequests)
            {
                TokenSourceRequests.Add((profile, settings, server));
            }

            return source;
        };
    }

    /// <summary>The name of the standard stream a console writes to, for <see cref="ScriptedPrompt.QuestionStreams"/>.</summary>
    private string StreamOf(IAnsiConsole console)
    {
        TextWriter writer = console.Profile.Out.Writer;
        return ReferenceEquals(writer, _stderr) ? ScriptedPrompt.StandardError
            : ReferenceEquals(writer, _stdout) ? ScriptedPrompt.StandardOutput
            : ScriptedPrompt.OtherStream;
    }

    /// <summary>Creates a fresh directory under the scratch directory, as the private temporary directories are.</summary>
    private string CreateTempDirectory(string prefix)
    {
        if (TempDirectoryFailure is { } failure)
        {
            throw failure;
        }

        string root = Path.Combine(_scratch.FullPath, TempParentName);
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, prefix + Path.GetRandomFileName());
        Directory.CreateDirectory(path);
        TempDirectories.Add(path);
        return path;
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        string path = request.RequestUri!.AbsolutePath;
        if (_methodRoutes.TryGetValue((request.Method.Method, path), out Func<HttpRequestMessage, HttpResponseMessage>? byMethod))
        {
            return byMethod(request);
        }

        if (_routes.TryGetValue(path, out Func<HttpResponseMessage>? respond))
        {
            return respond();
        }

        return JsonResponse(
            HttpStatusCode.NotFound,
            """{"type":"https://kyberware.net/problems/not-found","title":"Not found","status":404,"trace_id":"00-trace"}""",
            "application/problem+json");
    }
}
