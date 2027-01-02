using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using Kyberware.Cli.Credentials;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Http;

/// <summary>
/// Client of the Kyberware control-plane REST API (<c>/api/v1</c>).
/// </summary>
/// <remarks>
/// <para>
/// Every request carries <c>User-Agent: kyberware-cli/&lt;version&gt;</c>, <c>Accept: application/json</c>
/// and, when a credential is configured, exactly one credential header: <c>Authorization: Bearer</c>.
/// Bodies are written and read with <see cref="KyberwareJson.Default"/>, the server's own wire format.
/// </para>
/// <para>
/// In a token session the bearer comes from an <see cref="IAccessTokenSource"/>: every attempt asks it for the
/// token to send, and after a 401 it is asked once for a renewed token, with which the same request (the same
/// idempotency key and body bytes) is sent once more. A 401 comes from authentication, before the idempotency
/// filter reserves the key, so the second delivery is safe; it is not counted as a retry. The source's lines go to
/// this client's own callbacks (<see cref="TokenSourceLog"/>), and its exceptions end the request as they are.
/// </para>
/// <para>
/// A status outside the 2xx range becomes a <see cref="KyberwareApiException"/> carrying the parsed
/// problem document and the <c>Retry-After</c> wait. A redirect (3xx) is never followed, because the
/// credential would be dropped or sent elsewhere; it becomes a <see cref="CliException"/> with exit code
/// <see cref="ExitCodes.ServerError"/> that names the target. A request that never got an answer (DNS, connection,
/// TLS, timeout) becomes a <see cref="CliException"/> with exit code <see cref="ExitCodes.ServerError"/>.
/// Cancellation by the caller's token is passed through as <see cref="OperationCanceledException"/>.
/// </para>
/// <para>
/// Each answer of the management API has the header <see cref="ManagementApiVersion.Header"/> since <c>1.0.0-b1</c>. A
/// server without it ignores a parameter that it does not know, so its answer to a filtered list looks correct and is
/// not. Thus the answer to a <c>GET</c> and each refusal of such a server end the request
/// (<see cref="CliException.IsServerTooOld"/>, exit code <see cref="ExitCodes.ServerError"/>). The answer to a write that
/// succeeded is not checked: the change is made, and an error would invite a second one.
/// </para>
/// <para>
/// A <c>SendAsync</c> call that carries an idempotency key is sent up to
/// <see cref="WriteRetryPolicy.MaxAttempts"/> times with the same key and the same body bytes, each
/// time in a new request message, when <see cref="WriteRetryPolicy"/> says the failure is worth
/// another attempt, within the <see cref="WriteReplay"/> the caller passes. <see cref="GetAsync{T}"/> retries only
/// a rate limit, and only when asked to; <see cref="SendRawAsync"/> never retries by itself. A wait of 5 seconds or more is
/// announced through the notice callback; with a verbose log every retry is logged.
/// </para>
/// <para>
/// The credential and the sign-in tokens never appear in an exception message, in the verbose log or in
/// <see cref="object.ToString"/>; the verbose log receives only the request line, the status and
/// the elapsed time.
/// </para>
/// </remarks>
internal sealed class KyberwareApiClient
{
    /// <summary>Media type of JSON request and response bodies.</summary>
    private const string JsonMediaType = "application/json";

    /// <summary>Why a request got no answer when nothing more specific is known.</summary>
    private const string RequestFailed = "the request failed";

    /// <summary>Why a request got no answer when the HTTP client's timeout ended it.</summary>
    private const string TimedOut = "the request timed out";

    /// <summary>The shortest wait that is announced through the notice callback.</summary>
    private static readonly TimeSpan NoticeThreshold = TimeSpan.FromSeconds(5);

    /// <summary>Name of the header that makes a write safe to retry.</summary>
    private const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>What the path of each route of the management API has in it, after the base path of the server.</summary>
    private const string ManagementApiPath = "/api/v1/";

    /// <summary>Largest error body read in search of a problem document.</summary>
    private const int MaxErrorBodyBytes = 1024 * 1024;

    /// <summary>Hint shown with every failure to reach the server.</summary>
    private const string UnreachableHint = "Check the server address and the network connection, then try again.";

    /// <summary>Hint shown when the address answers, but not as the Kyberware API.</summary>
    internal const string ServerAddressHint =
        "Check the server address: it is the public address of the Kyberware control API, for example https://go.example.com.";

    /// <summary>
    /// Hint shown with an answer of a Kyberware server that this version of the CLI cannot read, such as a value it
    /// does not know.
    /// </summary>
    internal const string VersionHint = "Install the Kyberware CLI release that matches the server's version.";

    /// <summary>The message for a server from before the API that this client speaks.</summary>
    internal const string OldServer = "This server is too old for this CLI client.";

    /// <summary>What to do with <see cref="OldServer"/>.</summary>
    internal const string OldServerHint =
        "The server must have version 1.0.0-b1 or later. Update it first, or install the CLI client of the server's release.";

    /// <summary>The verbose line that says how <see cref="OldServer"/> was found, for a proxy that removes headers.</summary>
    internal const string NoApiVersionLine =
        "The answer has no " + ManagementApiVersion.Header + " header: the server is older than 1.0.0-b1, or a proxy removed the header.";

    /// <summary>The verbose line after a sign-in token was renewed because the server refused it.</summary>
    internal const string RenewedTokenLine = "Renewed the sign-in token after HTTP 401.";

    /// <summary>The message for a credential or token that cannot be sent in a header.</summary>
    private const string UnsendableCredential = "The stored credential contains characters that cannot be sent to the server.";

    /// <summary>The hint for a credential or token that cannot be sent in a header.</summary>
    private const string SignInAgainHint = "Sign in again with `kyberware login`.";

    /// <summary>The value of the <c>User-Agent</c> header.</summary>
    private static readonly string UserAgent = "kyberware-cli/" + CliApplication.ProductVersion;

    /// <summary>The HTTP client; owned by the caller.</summary>
    private readonly HttpClient _http;

    /// <summary>The credential sent as a bearer token, or <see langword="null"/> for anonymous requests.</summary>
    private readonly string? _credential;

    /// <summary>Receives one line per request when verbose output is on.</summary>
    private readonly Action<string>? _verboseLog;

    /// <summary>Waits between two attempts of a request.</summary>
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Receives the announcement of a long wait, or <see langword="null"/>.</summary>
    private readonly Action<string>? _notice;

    /// <summary>Hands out the sign-in token of a token session, or <see langword="null"/>.</summary>
    private readonly IAccessTokenSource? _tokens;

    /// <summary>The callbacks of this client, which every call of the token source gets.</summary>
    private readonly TokenSourceLog _tokenLog;

    /// <summary>Scheme, host, port and base path of the server, without a trailing slash.</summary>
    private readonly string _baseAddress;

    /// <summary>Creates a client for one server and one credential.</summary>
    /// <param name="http">The HTTP client used to send requests. The caller owns and disposes it.</param>
    /// <param name="server">
    /// The server's public address, for example <c>https://go.example.com</c>. A base path is kept;
    /// a query or fragment is ignored.
    /// </param>
    /// <param name="credential">
    /// The API key or access token to send as <c>Authorization: Bearer</c>, or <see langword="null"/>
    /// (or blank) for anonymous requests such as <c>GET /api/v1/auth/config</c>.
    /// </param>
    /// <param name="verboseLog">
    /// Receives a line such as <c>GET /api/v1/tenants/me → 200 (123 ms)</c> for every request, and a
    /// line for every retry, or <see langword="null"/>. Never receives a header value.
    /// </param>
    /// <param name="delay">
    /// Waits between two attempts of a request; <see cref="Task.Delay(TimeSpan, CancellationToken)"/>
    /// when <see langword="null"/>. Tests pass one that returns at once.
    /// </param>
    /// <param name="notice">
    /// Receives <c>Waiting &lt;n&gt; seconds before trying again (&lt;reason&gt;).</c> before a wait
    /// of 5 seconds or more, or <see langword="null"/>.
    /// </param>
    /// <param name="tokens">
    /// The token source of a token session, which hands out the bearer of every attempt and renews it after a 401,
    /// or <see langword="null"/>. Exclusive with <paramref name="credential"/>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="server"/> is not an absolute <c>http</c> or <c>https</c> address, or carries a
    /// user name or password; or both a credential and a token source are given.
    /// </exception>
    /// <exception cref="CliException">The credential holds characters that cannot be sent in a header.</exception>
    public KyberwareApiClient(
        HttpClient http,
        Uri server,
        string? credential,
        Action<string>? verboseLog = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Action<string>? notice = null,
        IAccessTokenSource? tokens = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(server);

        if (tokens is not null && !string.IsNullOrWhiteSpace(credential))
        {
            throw new ArgumentException("A client sends either a credential or the tokens of a token source, not both.", nameof(tokens));
        }

        if (!server.IsAbsoluteUri || server.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("The server address must be an absolute http or https URL.", nameof(server));
        }

        if (!string.IsNullOrEmpty(server.UserInfo))
        {
            throw new ArgumentException("The server address must not contain a user name or password.", nameof(server));
        }

        _http = http;
        Server = server;
        _verboseLog = verboseLog;
        _delay = delay ?? ((wait, cancellationToken) => Task.Delay(wait, cancellationToken));
        _notice = notice;
        _tokens = tokens;
        _tokenLog = new TokenSourceLog(verboseLog, notice);
        _baseAddress = server
            .GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
            .TrimEnd('/');

        if (string.IsNullOrWhiteSpace(credential))
        {
            _credential = null;
        }
        else if (IsHeaderSafe(credential))
        {
            _credential = credential;
        }
        else
        {
            throw new CliException(UnsendableCredential, ExitCodes.Unauthorized, SignInAgainHint);
        }
    }

    /// <summary>The server this client talks to, as it was given.</summary>
    public Uri Server { get; }

    /// <summary>
    /// The server address as shown to the user: scheme, host, port and base path, without a trailing
    /// slash, a query or user information.
    /// </summary>
    public string ServerDisplayName => _baseAddress;

    /// <summary>Sends a <c>GET</c> request and reads the JSON answer.</summary>
    /// <typeparam name="T">The type of the response body.</typeparam>
    /// <param name="path">The path below the server address, for example <c>/api/v1/tenants/me</c>.</param>
    /// <param name="query">
    /// Query parameters, sent in the dictionary's order with names and values escaped; entries whose
    /// value is <see langword="null"/> are left out. <see langword="null"/> for none.
    /// </param>
    /// <param name="cancellationToken">Cancels the request and any wait between attempts.</param>
    /// <param name="retryOnRateLimit">
    /// <see langword="true"/> to wait out a 429 whose <c>Retry-After</c> is at most 30 seconds (5 seconds
    /// when absent) and request the same address again, up to <see cref="WriteRetryPolicy.MaxAttempts"/>
    /// attempts. <see langword="false"/>, the default, sends the request once.
    /// </param>
    /// <returns>The deserialized response body.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">The server could not be reached or its answer could not be read.</exception>
    public Task<T> GetAsync<T>(
        string path,
        IReadOnlyDictionary<string, string?>? query,
        CancellationToken cancellationToken,
        bool retryOnRateLimit = false) =>
        GetWithWaitAsync<T>(path, query, retryOnRateLimit ? WriteRetryPolicy.MaxRetryAfter : null, cancellationToken);

    /// <summary>Reads a list to its end, or until the caller has enough items.</summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="path">The path below the server address, for example <c>/api/v1/domains</c>.</param>
    /// <param name="query">The filters, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancels the requests and any wait between attempts.</param>
    /// <param name="most">The most items to read, at least 1.</param>
    /// <param name="retryOnRateLimit">
    /// Whether a 429 of the first page is waited out, if its <c>Retry-After</c> is at most 30 seconds. A 429 of a later page
    /// always is, and for up to 60 seconds: a part of a list is no answer.
    /// </param>
    /// <returns>The items, at most <paramref name="most"/>, and whether the list has more.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">
    /// The server could not be reached, its answer could not be read, or the list has no end (<see cref="GetPagesAsync{T}"/>).
    /// </exception>
    public async Task<ApiList<T>> GetListAsync<T>(
        string path,
        IReadOnlyDictionary<string, string?>? query,
        CancellationToken cancellationToken,
        int most = int.MaxValue,
        bool retryOnRateLimit = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);

        List<T> items = [];
        TimeSpan? firstWait = retryOnRateLimit ? WriteRetryPolicy.MaxRetryAfter : null;
        await foreach (PagedResponse<T> page in GetPagesAsync<T>(path, query, () => most - items.Count, cancellationToken, firstWait))
        {
            items.AddRange(page.Items);
            if (items.Count >= most)
            {
                bool more = items.Count > most || !string.IsNullOrEmpty(page.NextCursor);
                return new ApiList<T>(items.Count > most ? items.GetRange(0, most) : items, more);
            }
        }

        return new ApiList<T>(items, HasMore: false);
    }

    /// <summary>
    /// Reads a list page by page, until the server sends no cursor or an empty page: each page has the filters and the
    /// cursor of the page before it.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="path">The path below the server address, for example <c>/api/v1/links</c>.</param>
    /// <param name="query">The filters, or <see langword="null"/> for none.</param>
    /// <param name="wanted">
    /// How many more items the caller wants, asked before each request, so that the last page is not larger than necessary.
    /// The <c>limit</c> of a page is this number, but at least 1 and at most <see cref="PageLimits.Max"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the requests and any wait between attempts.</param>
    /// <param name="firstWait">
    /// The longest <c>Retry-After</c> of a 429 that is waited out for the first page, or <see langword="null"/> to wait out
    /// none. For a later page it is always <see cref="WriteRetryPolicy.MaxPageRetryAfter"/>.
    /// </param>
    /// <returns>The pages in order. Stop the enumeration to stop the reading.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">
    /// The server could not be reached, its answer could not be read, or it sent the cursor of an earlier page again, so the
    /// list would never end (exit code <see cref="ExitCodes.ServerError"/>).
    /// </exception>
    public async IAsyncEnumerable<PagedResponse<T>> GetPagesAsync<T>(
        string path,
        IReadOnlyDictionary<string, string?>? query,
        Func<int> wanted,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        TimeSpan? firstWait = null)
    {
        ArgumentNullException.ThrowIfNull(wanted);

        HashSet<string> cursors = new(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            Dictionary<string, string?> parameters = new(query ?? new Dictionary<string, string?>(), StringComparer.Ordinal)
            {
                ["limit"] = Math.Clamp(wanted(), 1, PageLimits.Max).ToString(CultureInfo.InvariantCulture),
                ["cursor"] = cursor,
            };

            TimeSpan? longestWait = cursor is null ? firstWait : WriteRetryPolicy.MaxPageRetryAfter;
            PagedResponse<T> page = await GetWithWaitAsync<PagedResponse<T>>(path, parameters, longestWait, cancellationToken);
            if (page.Items is null)
            {
                throw Unreadable(HttpMethod.Get.Method, BuildUri(path, null));
            }

            yield return page;

            cursor = page.Items.Count == 0 ? null : page.NextCursor;
            if (!string.IsNullOrEmpty(cursor) && !cursors.Add(cursor))
            {
                throw Endless(path);
            }
        }
        while (!string.IsNullOrEmpty(cursor));
    }

    /// <summary>Sends a request with a JSON body and reads the JSON answer.</summary>
    /// <typeparam name="TRequest">The type of the request body.</typeparam>
    /// <typeparam name="TResponse">The type of the response body.</typeparam>
    /// <param name="method">The HTTP method, for example <see cref="HttpMethod.Post"/>.</param>
    /// <param name="path">The path below the server address, for example <c>/api/v1/links</c>.</param>
    /// <param name="body">The request body, serialized once with <see cref="KyberwareJson.Default"/>.</param>
    /// <param name="idempotencyKey">
    /// The <c>Idempotency-Key</c> to send, or <see langword="null"/>. With a key, a failure that
    /// <see cref="WriteRetryPolicy"/> retries is sent again with the same key and the same body bytes.
    /// </param>
    /// <param name="cancellationToken">Cancels the request and any wait between attempts.</param>
    /// <param name="replay">
    /// Which failures may be sent again: <see cref="WriteReplay.Safe"/>, the default, or
    /// <see cref="WriteReplay.NotProcessedOnly"/> for a write that is not repeat-safe.
    /// </param>
    /// <returns>The deserialized response body.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">The server could not be reached or its answer could not be read.</exception>
    public async Task<TResponse> SendAsync<TRequest, TResponse>(
        HttpMethod method,
        string path,
        TRequest body,
        string? idempotencyKey,
        CancellationToken cancellationToken,
        WriteReplay replay = WriteReplay.Safe)
    {
        ArgumentNullException.ThrowIfNull(method);

        Uri uri = BuildUri(path, null);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(body, KyberwareJson.Default);
        using HttpResponseMessage response = await SendAttemptsAsync(
            method,
            uri,
            json,
            idempotencyKey,
            retryWrites: HasKey(idempotencyKey),
            rateLimitWait: null,
            replay,
            cancellationToken);
        return await ReadJsonAsync<TResponse>(response, method.Method, uri, cancellationToken);
    }

    /// <summary>Sends a request with a JSON body and ignores the body of the answer.</summary>
    /// <typeparam name="TRequest">The type of the request body.</typeparam>
    /// <param name="method">The HTTP method, for example <see cref="HttpMethod.Post"/>.</param>
    /// <param name="path">The path below the server address, for example <c>/api/v1/admin/links/{id}/quarantine</c>.</param>
    /// <param name="body">The request body, serialized once with <see cref="KyberwareJson.Default"/>.</param>
    /// <param name="idempotencyKey">
    /// The <c>Idempotency-Key</c> to send, or <see langword="null"/>. With a key, a failure that
    /// <see cref="WriteRetryPolicy"/> retries is sent again with the same key and the same body bytes.
    /// </param>
    /// <param name="cancellationToken">Cancels the request and any wait between attempts.</param>
    /// <param name="replay">
    /// Which failures may be sent again: <see cref="WriteReplay.Safe"/>, the default, or
    /// <see cref="WriteReplay.NotProcessedOnly"/> for a write that is not repeat-safe.
    /// </param>
    /// <returns>A task that completes when the server answered with a 2xx status (204 and 200 alike).</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">The server could not be reached.</exception>
    public async Task SendAsync<TRequest>(
        HttpMethod method,
        string path,
        TRequest body,
        string? idempotencyKey,
        CancellationToken cancellationToken,
        WriteReplay replay = WriteReplay.Safe)
    {
        ArgumentNullException.ThrowIfNull(method);

        Uri uri = BuildUri(path, null);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(body, KyberwareJson.Default);
        using HttpResponseMessage response = await SendAttemptsAsync(
            method,
            uri,
            json,
            idempotencyKey,
            retryWrites: HasKey(idempotencyKey),
            rateLimitWait: null,
            replay,
            cancellationToken);
    }

    /// <summary>Sends a request without a body and reads the JSON answer, for example an archive.</summary>
    /// <typeparam name="TResponse">The type of the response body.</typeparam>
    /// <param name="method">The HTTP method, for example <see cref="HttpMethod.Post"/>.</param>
    /// <param name="path">The path below the server address, for example <c>/api/v1/links/{id}/archive</c>.</param>
    /// <param name="idempotencyKey">
    /// The <c>Idempotency-Key</c> to send, or <see langword="null"/>. With a key, a failure that
    /// <see cref="WriteRetryPolicy"/> retries is sent again with the same key.
    /// </param>
    /// <param name="cancellationToken">Cancels the request and any wait between attempts.</param>
    /// <param name="replay">
    /// Which failures may be sent again: <see cref="WriteReplay.Safe"/>, the default, or
    /// <see cref="WriteReplay.NotProcessedOnly"/> for a write that is not repeat-safe.
    /// </param>
    /// <returns>The deserialized response body.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">The server could not be reached or its answer could not be read.</exception>
    public async Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string path,
        string? idempotencyKey,
        CancellationToken cancellationToken,
        WriteReplay replay = WriteReplay.Safe)
    {
        ArgumentNullException.ThrowIfNull(method);

        Uri uri = BuildUri(path, null);
        using HttpResponseMessage response = await SendAttemptsAsync(
            method,
            uri,
            body: null,
            idempotencyKey,
            retryWrites: HasKey(idempotencyKey),
            rateLimitWait: null,
            replay,
            cancellationToken);
        return await ReadJsonAsync<TResponse>(response, method.Method, uri, cancellationToken);
    }

    /// <summary>Sends a request without a body and ignores the body of the answer.</summary>
    /// <param name="method">The HTTP method, for example <see cref="HttpMethod.Delete"/>.</param>
    /// <param name="path">The path below the server address, for example <c>/api/v1/api-keys/{id}</c>.</param>
    /// <param name="idempotencyKey">
    /// The <c>Idempotency-Key</c> to send, or <see langword="null"/>. With a key, a failure that
    /// <see cref="WriteRetryPolicy"/> retries is sent again with the same key.
    /// </param>
    /// <param name="cancellationToken">Cancels the request and any wait between attempts.</param>
    /// <param name="replay">
    /// Which failures may be sent again: <see cref="WriteReplay.Safe"/>, the default, or
    /// <see cref="WriteReplay.NotProcessedOnly"/> for a write that is not repeat-safe.
    /// </param>
    /// <returns>A task that completes when the server answered with a 2xx status.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">The server could not be reached.</exception>
    public async Task SendAsync(
        HttpMethod method,
        string path,
        string? idempotencyKey,
        CancellationToken cancellationToken,
        WriteReplay replay = WriteReplay.Safe)
    {
        ArgumentNullException.ThrowIfNull(method);

        Uri uri = BuildUri(path, null);
        using HttpResponseMessage response = await SendAttemptsAsync(
            method,
            uri,
            body: null,
            idempotencyKey,
            retryWrites: HasKey(idempotencyKey),
            rateLimitWait: null,
            replay,
            cancellationToken);
    }

    /// <summary>
    /// Sends a request the caller built, for streamed bodies and answers that are not JSON (NDJSON
    /// imports, CSV and ZIP exports, event streams).
    /// </summary>
    /// <remarks>
    /// The standard headers are applied as for every other request: the credential replaces any
    /// credential header the caller set, and <c>Accept: application/json</c> is added only when the
    /// caller set no <c>Accept</c>. A relative request URI is resolved against the server address; an
    /// absolute one must point at the same server, so the credential never leaves it. The answer is
    /// returned as soon as its headers arrived; a status outside 2xx still becomes a
    /// <see cref="KyberwareApiException"/>.
    /// <para>
    /// In a token session a 401 is answered with a renewed token once: <see cref="HttpClient"/> sends a message only
    /// once, so the renewed attempt is a new message cloned from the sent one (method, URI, version, version policy,
    /// every header but <c>Authorization</c>, and the options). A request with content is not repeated, because its
    /// content may be a stream that was read already; its 401 stands.
    /// </para>
    /// </remarks>
    /// <param name="request">The request. Its URI is relative to the server address or absolute on the same server.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The answer, which the caller disposes.</returns>
    /// <exception cref="ArgumentException">The request has no URI or targets a different server.</exception>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx and 3xx.</exception>
    /// <exception cref="CliException">
    /// The server could not be reached, or it redirected the request (<see cref="CliException.IsRedirect"/>), or the
    /// token source failed.
    /// </exception>
    public async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Uri uri = ResolveRawUri(request.RequestUri);
        request.RequestUri = uri;

        string? bearer = await BearerAsync(mayHaveBeenProcessed: false, cancellationToken);
        (HttpResponseMessage? response, string? failure) =
            await SendOnceAsync(request, bearer, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response is { StatusCode: HttpStatusCode.Unauthorized } unauthorized
            && _tokens is not null
            && bearer is not null
            && request.Content is null)
        {
            (response, failure) = await RenewAndResendRawAsync(request, unauthorized, bearer, cancellationToken);
        }

        if (response is null)
        {
            throw Unreachable(failure ?? RequestFailed);
        }

        KyberwareApiException? refused =
            await FailureOfAsync(response, request.Method, uri, mayHaveBeenProcessed: false, cancellationToken);
        if (refused is not null)
        {
            throw refused;
        }

        return response;
    }

    /// <summary>
    /// Sends a request without a body that the caller builds, and waits out a rate limit as
    /// <see cref="GetAsync{T}"/> does with <c>retryOnRateLimit</c>.
    /// </summary>
    /// <param name="create">Builds the request. Each attempt needs a new one.</param>
    /// <param name="cancellationToken">Cancels the request and any wait between attempts.</param>
    /// <returns>The answer, which the caller disposes.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx and 3xx.</exception>
    /// <exception cref="CliException">As for <see cref="SendRawAsync"/>.</exception>
    public async Task<HttpResponseMessage> SendRawWithWaitAsync(
        Func<HttpRequestMessage> create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);

        for (int attempt = 1; ; attempt++)
        {
            using HttpRequestMessage request = create();
            try
            {
                return await SendRawAsync(request, cancellationToken);
            }
            catch (KyberwareApiException refused) when (
                RetryDelay(attempt, refused, retryWrites: false, WriteRetryPolicy.MaxRetryAfter, WriteReplay.Safe) is TimeSpan wait)
            {
                await WaitBeforeRetryAsync(
                    request.Method.Method, request.RequestUri!, wait, DescribeRetryReason(refused), attempt + 1, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Reads the wait a <c>Retry-After</c> header asks for. Delta seconds are taken as they are; an
    /// HTTP date is measured from the response's <c>Date</c> header when present, otherwise from
    /// <paramref name="now"/>. A wait in the past counts as zero.
    /// </summary>
    /// <param name="headers">The response headers.</param>
    /// <param name="now">The current time, used when the response carries no <c>Date</c>.</param>
    /// <returns>The wait, or <see langword="null"/> when there is no valid <c>Retry-After</c>.</returns>
    internal static TimeSpan? ReadRetryAfter(HttpResponseHeaders headers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(headers);

        RetryConditionHeaderValue? retryAfter = headers.RetryAfter;
        if (retryAfter?.Delta is TimeSpan delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter?.Date is DateTimeOffset date)
        {
            TimeSpan wait = date - (headers.Date ?? now);
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    /// <summary>Sends a <c>GET</c> request, waits out a rate limit as long as the caller permits, and reads the JSON answer.</summary>
    /// <typeparam name="T">The type of the response body.</typeparam>
    /// <param name="path">The path below the server address.</param>
    /// <param name="query">The query parameters, or <see langword="null"/> for none.</param>
    /// <param name="rateLimitWait">The longest <c>Retry-After</c> of a 429 to wait out, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancels the request and any wait between attempts.</param>
    /// <returns>The deserialized response body.</returns>
    private async Task<T> GetWithWaitAsync<T>(
        string path,
        IReadOnlyDictionary<string, string?>? query,
        TimeSpan? rateLimitWait,
        CancellationToken cancellationToken)
    {
        Uri uri = BuildUri(path, query);
        using HttpResponseMessage response = await SendAttemptsAsync(
            HttpMethod.Get,
            uri,
            body: null,
            idempotencyKey: null,
            retryWrites: false,
            rateLimitWait,
            WriteReplay.Safe,
            cancellationToken);
        return await ReadJsonAsync<T>(response, HttpMethod.Get.Method, uri, cancellationToken);
    }

    /// <summary>
    /// After a 401 to a raw request of a token session: asks the token source for a renewed token and sends a
    /// clone of the request with it.
    /// </summary>
    /// <param name="sent">The request that was refused; it is not sent again.</param>
    /// <param name="unauthorized">The 401 answer; disposed unless it stands.</param>
    /// <param name="bearer">The token the refused request carried.</param>
    /// <param name="cancellationToken">Cancels the renewal and the request.</param>
    /// <returns>
    /// The answer to the renewed request, or no answer and why; the 401 itself when there is no renewed token.
    /// </returns>
    private async Task<(HttpResponseMessage? Response, string? Failure)> RenewAndResendRawAsync(
        HttpRequestMessage sent,
        HttpResponseMessage unauthorized,
        string bearer,
        CancellationToken cancellationToken)
    {
        string? renewed = await RenewOrDisposeAsync(unauthorized, bearer, mayHaveBeenProcessed: false, cancellationToken);
        if (renewed is null)
        {
            return (unauthorized, null);
        }

        Log(RenewedTokenLine);
        using HttpRequestMessage again = CloneForRenewal(sent);
        return await SendOnceAsync(again, renewed, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>
    /// Sends a request up to <see cref="WriteRetryPolicy.MaxAttempts"/> times, each attempt in a new
    /// request message over the same body bytes and with the same idempotency key, as long as
    /// <see cref="WriteRetryPolicy"/> allows another attempt.
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="uri">The absolute URI on the server.</param>
    /// <param name="body">The serialized JSON body, or <see langword="null"/> for a request without one.</param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c>, or <see langword="null"/>.</param>
    /// <param name="retryWrites">Whether the write retries of <see cref="WriteRetryPolicy"/> apply.</param>
    /// <param name="rateLimitWait">
    /// The longest <c>Retry-After</c> of a 429 that is waited out when <paramref name="retryWrites"/> is off, or
    /// <see langword="null"/> to wait out none.
    /// </param>
    /// <param name="replay">Which failures the write retries may send again.</param>
    /// <param name="cancellationToken">Cancels the request and the waits.</param>
    /// <returns>The answer with a 2xx status, which the caller disposes.</returns>
    /// <remarks>
    /// A missing answer is turned into the <see cref="CliException"/> of <see cref="Unreachable"/> only
    /// when no further attempt follows, so a retried connection failure leaves no trace but the verbose log.
    /// In a token session every attempt asks the token source for its bearer first, and a 401 is answered with a
    /// renewed token once (<see cref="SendAttemptAsync"/>).
    /// </remarks>
    private async Task<HttpResponseMessage> SendAttemptsAsync(
        HttpMethod method,
        Uri uri,
        byte[]? body,
        string? idempotencyKey,
        bool retryWrites,
        TimeSpan? rateLimitWait,
        WriteReplay replay,
        CancellationToken cancellationToken)
    {
        // Whether an earlier attempt of this call may have been processed: it got no answer, or an answer other
        // than 401 and 429, which the server gives before it acts on a request.
        bool mayHaveBeenProcessed = false;
        for (int attempt = 1; ; attempt++)
        {
            string? bearer = await BearerAsync(mayHaveBeenProcessed, cancellationToken);
            (HttpResponseMessage? response, string? failure) =
                await SendAttemptAsync(method, uri, body, idempotencyKey, bearer, mayHaveBeenProcessed, cancellationToken);

            TimeSpan? wait;
            string reason;
            if (response is null)
            {
                mayHaveBeenProcessed = true;
                reason = failure ?? RequestFailed;
                wait = retryWrites ? WriteRetryPolicy.NextDelay(attempt, null, null, null, noResponse: true, replay) : null;
                if (wait is null)
                {
                    throw Unreachable(reason);
                }
            }
            else
            {
                KyberwareApiException? refused =
                    await FailureOfAsync(response, method, uri, mayHaveBeenProcessed, cancellationToken);
                if (refused is null)
                {
                    return response;
                }

                mayHaveBeenProcessed |= refused.StatusCode is not (401 or 429);
                wait = RetryDelay(attempt, refused, retryWrites, rateLimitWait, replay);
                if (wait is null)
                {
                    throw refused;
                }

                reason = DescribeRetryReason(refused);
            }

            await WaitBeforeRetryAsync(method.Method, uri, wait.Value, reason, attempt + 1, cancellationToken);
        }
    }

    /// <summary>
    /// Sends one attempt of a request in a new request message. In a token session a 401 is answered once with a
    /// renewed token: the same request, with the same idempotency key and body bytes, in another new message.
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="uri">The absolute URI on the server.</param>
    /// <param name="body">The serialized JSON body, or <see langword="null"/> for a request without one.</param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c>, or <see langword="null"/>.</param>
    /// <param name="bearer">The bearer to send, or <see langword="null"/> for none.</param>
    /// <param name="mayHaveBeenProcessed">Whether an earlier attempt of the call may have been processed.</param>
    /// <param name="cancellationToken">Cancels the renewal and the request.</param>
    /// <returns>The answer, whatever its status, which the caller disposes; or no answer and why.</returns>
    private async Task<(HttpResponseMessage? Response, string? Failure)> SendAttemptAsync(
        HttpMethod method,
        Uri uri,
        byte[]? body,
        string? idempotencyKey,
        string? bearer,
        bool mayHaveBeenProcessed,
        CancellationToken cancellationToken)
    {
        (HttpResponseMessage? Response, string? Failure) result;
        using (HttpRequestMessage request = CreateRequest(method, uri, body, idempotencyKey))
        {
            result = await SendOnceAsync(request, bearer, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }

        if (result.Response is not { StatusCode: HttpStatusCode.Unauthorized } unauthorized || _tokens is null || bearer is null)
        {
            return result;
        }

        string? renewed = await RenewOrDisposeAsync(unauthorized, bearer, mayHaveBeenProcessed, cancellationToken);
        if (renewed is null)
        {
            return result;
        }

        Log(RenewedTokenLine);
        using HttpRequestMessage again = CreateRequest(method, uri, body, idempotencyKey);
        return await SendOnceAsync(again, renewed, HttpCompletionOption.ResponseContentRead, cancellationToken);
    }

    /// <summary>A new request message with the JSON body bytes and the idempotency key, when given.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="uri">The absolute URI on the server.</param>
    /// <param name="body">The serialized JSON body, or <see langword="null"/> for a request without one.</param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c>, or <see langword="null"/>.</param>
    /// <returns>The message, which the caller disposes.</returns>
    private static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, byte[]? body, string? idempotencyKey)
    {
        HttpRequestMessage request = new(method, uri);
        if (body is not null)
        {
            request.Content = CreateJsonContent(body);
        }

        AddIdempotencyKey(request, idempotencyKey);
        return request;
    }

    /// <summary>
    /// A new request message for the renewed attempt of a raw request: the method, URI, version, version policy,
    /// every header but <c>Authorization</c>, and the options of the sent one, without content.
    /// </summary>
    /// <param name="sent">The request that was sent.</param>
    /// <returns>The message, which the caller disposes.</returns>
    private static HttpRequestMessage CloneForRenewal(HttpRequestMessage sent)
    {
        HttpRequestMessage clone = new(sent.Method, sent.RequestUri)
        {
            Version = sent.Version,
            VersionPolicy = sent.VersionPolicy,
        };

        foreach (KeyValuePair<string, IEnumerable<string>> header in sent.Headers)
        {
            if (!string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
            {
                _ = clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        IDictionary<string, object?> options = clone.Options;
        foreach (KeyValuePair<string, object?> option in sent.Options)
        {
            options[option.Key] = option.Value;
        }

        return clone;
    }

    /// <summary>
    /// The bearer of the next attempt: the credential, or in a token session the token source's current token.
    /// </summary>
    /// <param name="mayHaveBeenProcessed">Whether an earlier attempt of the call may have been processed.</param>
    /// <param name="cancellationToken">Cancels a renewal.</param>
    /// <returns>The bearer, or <see langword="null"/> for an anonymous request.</returns>
    /// <exception cref="CliException">
    /// The token source failed; <see cref="CliException.RequestNotSent"/> is set on that same instance when no
    /// attempt of the call may have been processed.
    /// </exception>
    private async Task<string?> BearerAsync(bool mayHaveBeenProcessed, CancellationToken cancellationToken)
    {
        if (_tokens is null)
        {
            return _credential;
        }

        string token;
        try
        {
            token = await _tokens.GetAsync(_tokenLog, cancellationToken);
        }
        catch (CliException exception)
        {
            MarkNotSent(exception, mayHaveBeenProcessed);
            throw;
        }

        return Sendable(token, mayHaveBeenProcessed);
    }

    /// <summary>
    /// After a 401 in a token session: asks the token source for a renewed token, and disposes the 401 answer
    /// unless it stands.
    /// </summary>
    /// <param name="unauthorized">The 401 answer.</param>
    /// <param name="rejected">The token the refused request carried.</param>
    /// <param name="mayHaveBeenProcessed">Whether an earlier attempt of the call may have been processed.</param>
    /// <param name="cancellationToken">Cancels the renewal.</param>
    /// <returns>
    /// The renewed token, after which the answer is disposed; or <see langword="null"/>, and the answer stays
    /// open for the caller, because the 401 stands.
    /// </returns>
    /// <exception cref="CliException">
    /// The token source failed (the answer is disposed); <see cref="CliException.RequestNotSent"/> is set on that
    /// same instance when no earlier attempt of the call may have been processed.
    /// </exception>
    private async Task<string?> RenewOrDisposeAsync(
        HttpResponseMessage unauthorized,
        string rejected,
        bool mayHaveBeenProcessed,
        CancellationToken cancellationToken)
    {
        string? renewed = null;
        bool stands = false;
        try
        {
            renewed = await _tokens!.RenewAsync(rejected, _tokenLog, cancellationToken);
            stands = renewed is null;
        }
        catch (CliException exception)
        {
            MarkNotSent(exception, mayHaveBeenProcessed);
            throw;
        }
        finally
        {
            if (!stands)
            {
                unauthorized.Dispose();
            }
        }

        return renewed is null ? null : Sendable(renewed, mayHaveBeenProcessed);
    }

    /// <summary>Marks a failure of the token source as one before which nothing was processed, when that is so.</summary>
    /// <param name="exception">The failure, rethrown by the caller as the same instance.</param>
    /// <param name="mayHaveBeenProcessed">Whether an earlier attempt of the call may have been processed.</param>
    private static void MarkNotSent(CliException exception, bool mayHaveBeenProcessed)
    {
        if (!mayHaveBeenProcessed)
        {
            exception.RequestNotSent = true;
        }
    }

    /// <summary>Checks that a token from the token source can be sent in a header.</summary>
    /// <param name="token">The token.</param>
    /// <param name="mayHaveBeenProcessed">Whether an earlier attempt of the call may have been processed.</param>
    /// <returns>The token.</returns>
    /// <exception cref="CliException">
    /// The token is blank or holds characters that cannot be sent in a header (exit code
    /// <see cref="ExitCodes.Unauthorized"/>).
    /// </exception>
    private static string Sendable(string token, bool mayHaveBeenProcessed)
    {
        if (string.IsNullOrWhiteSpace(token) || !IsHeaderSafe(token))
        {
            throw new CliException(UnsendableCredential, ExitCodes.Unauthorized, SignInAgainHint)
            {
                RequestNotSent = !mayHaveBeenProcessed,
            };
        }

        return token;
    }

    /// <summary>
    /// Applies the standard headers and sends a request once. A missing answer is reported, not thrown,
    /// so the caller decides whether another attempt follows.
    /// </summary>
    /// <param name="request">The request with an absolute URI on the server.</param>
    /// <param name="bearer">The credential or token to send as <c>Authorization: Bearer</c>, or <see langword="null"/>.</param>
    /// <param name="completion">When <see cref="HttpClient"/> hands back the answer.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>
    /// The answer, whatever its status, which the caller disposes; or no answer and why, as a
    /// lower-case phrase without a final period.
    /// </returns>
    private async Task<(HttpResponseMessage? Response, string? Failure)> SendOnceAsync(
        HttpRequestMessage request,
        string? bearer,
        HttpCompletionOption completion,
        CancellationToken cancellationToken)
    {
        ApplyStandardHeaders(request, bearer);

        Uri uri = request.RequestUri!;
        string method = request.Method.Method;
        string target = uri.PathAndQuery;
        long started = Stopwatch.GetTimestamp();

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, completion, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            string reason = DescribeFailure(exception);
            Log(string.Create(CultureInfo.InvariantCulture, $"{method} {target} → failed: {reason} ({ElapsedMilliseconds(started)} ms)"));
            return (null, reason);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log(string.Create(CultureInfo.InvariantCulture, $"{method} {target} → timed out ({ElapsedMilliseconds(started)} ms)"));
            return (null, TimedOut);
        }

        Log(string.Create(
            CultureInfo.InvariantCulture,
            $"{method} {target} → {(int)response.StatusCode} ({ElapsedMilliseconds(started)} ms)"));
        return (response, null);
    }

    /// <summary>
    /// Checks an answer. A 2xx answer is left open for the caller; any other answer is disposed, and a redirect
    /// throws at once, as does the answer of a server that is too old.
    /// </summary>
    /// <remarks>
    /// A server is too old only when the answer comes from a Kyberware server and does not name its API. Another answer
    /// without the header comes from a wrong address or from a proxy, for example an empty 404 of an edge node or a 429 of
    /// a gateway, and it keeps its own explanation. A problem document of a Kyberware server has a <c>trace_id</c>, and a
    /// 2xx answer has a media type that is not the one of a web page.
    /// </remarks>
    /// <param name="response">The answer.</param>
    /// <param name="method">The HTTP method of the request.</param>
    /// <param name="uri">The URI of the request.</param>
    /// <param name="mayHaveBeenProcessed">Whether an earlier attempt of the call may have been processed.</param>
    /// <param name="cancellationToken">Cancels reading an error body.</param>
    /// <returns><see langword="null"/> for a 2xx answer, otherwise the failure to throw or retry.</returns>
    /// <exception cref="CliException">
    /// The answer is a redirect (3xx), which is never followed, or the server is too old
    /// (<see cref="CliException.IsServerTooOld"/>).
    /// </exception>
    private async Task<KyberwareApiException?> FailureOfAsync(
        HttpResponseMessage response,
        HttpMethod method,
        Uri uri,
        bool mayHaveBeenProcessed,
        CancellationToken cancellationToken)
    {
        bool unnamed = uri.AbsolutePath.Contains(ManagementApiPath, StringComparison.Ordinal)
            && !response.Headers.Contains(ManagementApiVersion.Header);
        if (response.IsSuccessStatusCode)
        {
            if (unnamed
                && method == HttpMethod.Get
                && response.Content.Headers.ContentType?.MediaType is not (null or "text/html" or "text/plain"))
            {
                response.Dispose();
                throw ServerTooOld(requestNotSent: false);
            }

            return null;
        }

        using (response)
        {
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                throw Redirected(uri, response.Headers.Location);
            }

            KyberwareApiException refused = await CreateFailureAsync(response, method.Method, uri.AbsolutePath, cancellationToken);
            return unnamed && refused is { StatusCode: < 500, Problem.TraceId: not null }
                ? throw ServerTooOld(requestNotSent: !mayHaveBeenProcessed)
                : refused;
        }
    }

    /// <summary>The wait before the next attempt after a refused one, or <see langword="null"/> for none.</summary>
    /// <param name="attempt">The number of the attempt that was refused.</param>
    /// <param name="refused">The refusal.</param>
    /// <param name="retryWrites">Whether the write retries apply.</param>
    /// <param name="rateLimitWait">The longest wait for a rate limit when they do not, or <see langword="null"/> for none.</param>
    /// <param name="replay">Which failures the write retries may send again.</param>
    /// <returns>The wait, or <see langword="null"/>.</returns>
    private static TimeSpan? RetryDelay(
        int attempt,
        KyberwareApiException refused,
        bool retryWrites,
        TimeSpan? rateLimitWait,
        WriteReplay replay)
    {
        HttpStatusCode status = (HttpStatusCode)refused.StatusCode;
        if (retryWrites)
        {
            return WriteRetryPolicy.NextDelay(attempt, status, refused.Problem, refused.RetryAfter, noResponse: false, replay);
        }

        if (rateLimitWait is not null && status == HttpStatusCode.TooManyRequests)
        {
            return WriteRetryPolicy.NextDelay(
                attempt, status, refused.Problem, refused.RetryAfter, noResponse: false, longest: rateLimitWait);
        }

        return null;
    }

    /// <summary>Why a refused attempt is tried again, for the wait announcement.</summary>
    /// <param name="refused">The refusal.</param>
    /// <returns>A lower-case phrase without a final period.</returns>
    private static string DescribeRetryReason(KyberwareApiException refused)
    {
        if ((HttpStatusCode)refused.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return "the server's rate limit was reached";
        }

        if (WriteRetryPolicy.IsInProgress(refused.Problem))
        {
            return "an earlier attempt of this request is still running";
        }

        return string.Create(CultureInfo.InvariantCulture, $"the server answered with HTTP {refused.StatusCode}");
    }

    /// <summary>
    /// Announces a long wait, logs the retry and waits. The announcement is
    /// <c>Waiting &lt;n&gt; seconds before trying again (&lt;reason&gt;).</c>; the verbose line is
    /// <c>Retrying &lt;METHOD&gt; &lt;path&gt; in &lt;n&gt; s (attempt &lt;k&gt; of 3).</c>
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="uri">The URI of the request.</param>
    /// <param name="wait">The wait.</param>
    /// <param name="reason">Why the request is sent again.</param>
    /// <param name="nextAttempt">The number of the attempt that follows the wait.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when the wait is over.</returns>
    private async Task WaitBeforeRetryAsync(
        string method,
        Uri uri,
        TimeSpan wait,
        string reason,
        int nextAttempt,
        CancellationToken cancellationToken)
    {
        long seconds = (long)Math.Ceiling(wait.TotalSeconds);
        if (wait >= NoticeThreshold)
        {
            _notice?.Invoke(string.Create(CultureInfo.InvariantCulture, $"Waiting {seconds} seconds before trying again ({reason})."));
        }

        Log(string.Create(
            CultureInfo.InvariantCulture,
            $"Retrying {method} {uri.AbsolutePath} in {seconds} s (attempt {nextAttempt} of {WriteRetryPolicy.MaxAttempts})."));
        await _delay(wait, cancellationToken);
    }

    /// <summary>Whether an idempotency key is given, which makes a write safe to retry.</summary>
    /// <param name="idempotencyKey">The key, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> for a key that is not blank.</returns>
    private static bool HasKey(string? idempotencyKey) => !string.IsNullOrWhiteSpace(idempotencyKey);

    /// <summary>Sets the credential, <c>User-Agent</c> and <c>Accept</c> headers on a request.</summary>
    /// <param name="request">The request.</param>
    /// <param name="bearer">The credential or token to send, or <see langword="null"/> for none.</param>
    private static void ApplyStandardHeaders(HttpRequestMessage request, string? bearer)
    {
        // Exactly one credential header: the server refuses a request that carries two.
        _ = request.Headers.Remove("X-Api-Key");
        request.Headers.Authorization = bearer is null ? null : new AuthenticationHeaderValue("Bearer", bearer);

        request.Headers.UserAgent.Clear();
        _ = request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        if (request.Headers.Accept.Count == 0)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(JsonMediaType));
        }
    }

    /// <summary>Builds the absolute URI of a request from a path and query parameters.</summary>
    /// <param name="path">The path below the server address.</param>
    /// <param name="query">The query parameters, or <see langword="null"/>.</param>
    /// <returns>The absolute URI.</returns>
    private Uri BuildUri(string path, IReadOnlyDictionary<string, string?>? query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        StringBuilder builder = new(_baseAddress);
        if (!path.StartsWith('/'))
        {
            builder.Append('/');
        }

        builder.Append(path);

        if (query is not null)
        {
            char separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
            foreach (KeyValuePair<string, string?> parameter in query)
            {
                if (parameter.Value is null)
                {
                    continue;
                }

                builder
                    .Append(separator)
                    .Append(Uri.EscapeDataString(parameter.Key))
                    .Append('=')
                    .Append(Uri.EscapeDataString(parameter.Value));
                separator = '&';
            }
        }

        return new Uri(builder.ToString(), UriKind.Absolute);
    }

    /// <summary>Resolves the URI of a caller-built request against the server address.</summary>
    /// <param name="requestUri">The request URI.</param>
    /// <returns>The absolute URI on the server.</returns>
    private Uri ResolveRawUri(Uri? requestUri)
    {
        if (requestUri is null)
        {
            throw new ArgumentException("The request has no URI.", nameof(requestUri));
        }

        if (!requestUri.IsAbsoluteUri)
        {
            return BuildUri(requestUri.OriginalString, null);
        }

        bool sameServer = Uri.Compare(
            requestUri,
            Server,
            UriComponents.SchemeAndServer,
            UriFormat.SafeUnescaped,
            StringComparison.OrdinalIgnoreCase) == 0;
        if (!sameServer || !string.IsNullOrEmpty(requestUri.UserInfo))
        {
            throw new ArgumentException("The request must target the configured Kyberware server.", nameof(requestUri));
        }

        return requestUri;
    }

    /// <summary>Reads a JSON response body.</summary>
    /// <typeparam name="T">The type of the body.</typeparam>
    /// <param name="response">The answer with a 2xx status.</param>
    /// <param name="method">The HTTP method of the request, for the error message.</param>
    /// <param name="uri">The URI of the request, for the error message.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The body.</returns>
    /// <exception cref="CliException">
    /// The answer declares a media type other than JSON (the cause is a
    /// <see cref="NotJsonResponseException"/>), or its JSON cannot be read.
    /// </exception>
    private async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, string method, Uri uri, CancellationToken cancellationToken)
    {
        // A web page or another non-JSON answer means the address is not the API; only JSON that
        // does not parse points at a version mismatch.
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && !IsJsonMediaType(mediaType))
        {
            throw NotJson(method, uri, mediaType);
        }

        T? value;
        try
        {
            value = await response.Content.ReadFromJsonAsync<T>(KyberwareJson.Default, cancellationToken);
        }
        catch (JsonException)
        {
            throw Unreadable(method, uri);
        }
        catch (HttpRequestException exception)
        {
            throw Unreachable(DescribeFailure(exception));
        }
        catch (IOException)
        {
            throw Unreachable("the connection closed before the response was complete");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Unreachable(TimedOut);
        }

        return value ?? throw Unreadable(method, uri);
    }

    /// <summary>The exception for a server that could not be reached.</summary>
    /// <param name="reason">Why, as a lower-case phrase without a final period.</param>
    /// <returns>The exception.</returns>
    private CliException Unreachable(string reason) =>
        new($"Cannot reach the Kyberware server at {_baseAddress}: {reason}.", ExitCodes.ServerError, UnreachableHint);

    /// <summary>The exception for a server from before the API that this client speaks.</summary>
    /// <param name="requestNotSent">Whether no attempt of the call can have been processed.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    private CliException ServerTooOld(bool requestNotSent)
    {
        Log(NoApiVersionLine);
        return new CliException(OldServer, ExitCodes.ServerError, OldServerHint)
        {
            RequestNotSent = requestNotSent,
            IsServerTooOld = true,
        };
    }

    /// <summary>The exception for a list that the server never ends, because it sent the cursor of an earlier page again.</summary>
    /// <param name="path">The path of the list.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    private CliException Endless(string path) =>
        new(
            $"The Kyberware server at {_baseAddress} answered GET {path} with the cursor of an earlier page, so the list has no end.",
            ExitCodes.ServerError,
            "Try again. If it keeps failing, contact the server operator.");

    /// <summary>The exception for an answer that sends the request elsewhere (3xx), which is never followed.</summary>
    /// <param name="requestUri">The URI of the request.</param>
    /// <param name="location">The <c>Location</c> header of the answer, or <see langword="null"/>.</param>
    /// <returns>The exception.</returns>
    /// <remarks>
    /// Only the scheme, host and port of the target are named: its path or query may carry anything.
    /// </remarks>
    private CliException Redirected(Uri requestUri, Uri? location)
    {
        string? target = null;
        if (location is not null)
        {
            // On Unix a Location such as "/path" parses as an absolute file URI; resolve it as the
            // relative reference it is.
            Uri? absolute = null;
            if (location.IsAbsoluteUri && location.Scheme != Uri.UriSchemeFile)
            {
                absolute = location;
            }
            else if (Uri.TryCreate(location.OriginalString, UriKind.Relative, out Uri? relative))
            {
                _ = Uri.TryCreate(requestUri, relative, out absolute);
            }

            if (absolute is not null && absolute.Scheme is "http" or "https")
            {
                target = absolute.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
            }
        }

        return new(
            $"The Kyberware server at {_baseAddress} redirected the request{(target is null ? string.Empty : " to " + target)}. "
                + "The CLI does not follow redirects, so the API key is never sent to another address.",
            ExitCodes.ServerError,
            "Use the address the server redirects to, for example `kyberware login --server https://...`.")
        {
            IsRedirect = true,
        };
    }

    /// <summary>The exception for a 2xx answer whose body is not the expected JSON.</summary>
    /// <param name="method">The HTTP method of the request.</param>
    /// <param name="uri">The URI of the request.</param>
    /// <returns>The exception.</returns>
    private CliException Unreadable(string method, Uri uri) =>
        new(
            $"The Kyberware server at {_baseAddress} answered {method} {uri.AbsolutePath} "
                + "with a response this version of the CLI cannot read.",
            ExitCodes.ServerError,
            $"Check that {_baseAddress} is the address of a Kyberware server and that the CLI matches the server version.");

    /// <summary>The exception for a 2xx answer that is not JSON, for example a web page.</summary>
    /// <param name="method">The HTTP method of the request.</param>
    /// <param name="uri">The URI of the request.</param>
    /// <param name="mediaType">The media type the answer declared.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    private CliException NotJson(string method, Uri uri, string mediaType) =>
        new(
            $"The server at {_baseAddress} does not answer like a Kyberware server: {method} "
                + $"{uri.AbsolutePath} returned {mediaType} instead of JSON.",
            ExitCodes.ServerError,
            ServerAddressHint,
            new NotJsonResponseException("The answer is " + mediaType + ", not JSON."));

    /// <summary>Whether a media type names JSON: <c>application/json</c>, <c>text/json</c> or a <c>+json</c> type.</summary>
    /// <param name="mediaType">The media type without parameters.</param>
    /// <returns><see langword="true"/> for a JSON media type.</returns>
    internal static bool IsJsonMediaType(string mediaType)
    {
        ArgumentNullException.ThrowIfNull(mediaType);
        return string.Equals(mediaType, JsonMediaType, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "text/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Writes one line to the verbose log, when there is one.</summary>
    /// <param name="line">The line.</param>
    private void Log(string line) => _verboseLog?.Invoke(line);

    /// <summary>Adds the <c>Idempotency-Key</c> header when a key is given.</summary>
    /// <param name="request">The request.</param>
    /// <param name="idempotencyKey">The key, or <see langword="null"/>.</param>
    private static void AddIdempotencyKey(HttpRequestMessage request, string? idempotencyKey)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.Add(IdempotencyKeyHeader, idempotencyKey.Trim());
        }
    }

    /// <summary>
    /// Wraps a body serialized with the server's wire format in a new content object, so every
    /// attempt of a request sends the same bytes in a request message of its own.
    /// </summary>
    /// <param name="json">The UTF-8 JSON body.</param>
    /// <returns>The content, with <c>Content-Type: application/json; charset=utf-8</c>.</returns>
    private static ByteArrayContent CreateJsonContent(byte[] json)
    {
        ByteArrayContent content = new(json);
        content.Headers.ContentType = new MediaTypeHeaderValue(JsonMediaType, "utf-8");
        return content;
    }

    /// <summary>Builds the exception for an answer outside 2xx.</summary>
    /// <param name="response">The answer.</param>
    /// <param name="method">The HTTP method of the request.</param>
    /// <param name="path">The request path.</param>
    /// <param name="cancellationToken">Cancels reading the body.</param>
    /// <returns>The exception.</returns>
    private static async Task<KyberwareApiException> CreateFailureAsync(
        HttpResponseMessage response,
        string method,
        string path,
        CancellationToken cancellationToken)
    {
        byte[] body = await ReadErrorBodyAsync(response.Content, cancellationToken);
        ApiProblem? problem = ApiProblem.TryParse(body);
        TimeSpan? retryAfter = ReadRetryAfter(response.Headers, DateTimeOffset.UtcNow);
        return new KyberwareApiException(method, path, (int)response.StatusCode, problem, retryAfter, response.Headers.Date);
    }

    /// <summary>
    /// Reads at most <see cref="MaxErrorBodyBytes"/> of an error body. A larger body, or one that
    /// cannot be read to the end, counts as empty: the status code alone still describes the failure.
    /// </summary>
    /// <param name="content">The response content.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The body, or an empty array.</returns>
    private static async Task<byte[]> ReadErrorBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
            using MemoryStream copy = new();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
            {
                if (copy.Length + read > MaxErrorBodyBytes)
                {
                    return [];
                }

                copy.Write(chunk.AsSpan(0, read));
            }

            return copy.ToArray();
        }
        catch (HttpRequestException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    /// <summary>Describes why a request got no answer, as a lower-case phrase without a final period.</summary>
    /// <param name="exception">The failure.</param>
    /// <returns>The phrase.</returns>
    /// <remarks>Shared with <see cref="AnonymousDownloader"/>, so both explain a failure in the same words.</remarks>
    internal static string DescribeFailure(HttpRequestException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            return "the connection was refused";
        }

        return exception.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "the host name could not be resolved",
            HttpRequestError.ConnectionError => "the connection could not be established",
            HttpRequestError.SecureConnectionError => "the secure (TLS) connection could not be established",
            HttpRequestError.HttpProtocolError => "the server broke the HTTP protocol",
            HttpRequestError.ExtendedConnectNotSupported => "the server does not support the requested protocol",
            HttpRequestError.VersionNegotiationError => "the HTTP version could not be negotiated",
            HttpRequestError.UserAuthenticationError => "the proxy or server refused the connection credentials",
            HttpRequestError.ProxyTunnelError => "the connection through the proxy failed",
            HttpRequestError.InvalidResponse => "the server sent an invalid HTTP response",
            HttpRequestError.ResponseEnded => "the connection closed before the response was complete",
            HttpRequestError.ConfigurationLimitExceeded => "the response exceeded a configured limit",
            _ => "the request failed",
        };
    }

    /// <summary>Whether a credential consists only of characters allowed in a header token.</summary>
    /// <param name="credential">The credential.</param>
    /// <returns><see langword="true"/> when every character is printable ASCII other than a space.</returns>
    internal static bool IsHeaderSafe(string credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        foreach (char c in credential)
        {
            if (c is < '!' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Milliseconds since a <see cref="Stopwatch"/> timestamp, rounded down.</summary>
    /// <param name="started">The timestamp.</param>
    /// <returns>The elapsed milliseconds.</returns>
    private static long ElapsedMilliseconds(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
