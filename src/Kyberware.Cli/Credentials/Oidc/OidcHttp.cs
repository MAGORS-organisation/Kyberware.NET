using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

using Kyberware.Cli.Http;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Sends the requests of single sign-on to the identity provider: the discovery document, the token, device and
/// revocation endpoints. These are not Kyberware API requests: no credential, no <c>Idempotency-Key</c> and no
/// retries.
/// </summary>
/// <remarks>
/// <para>
/// Every request carries <c>Accept: application/json</c> and <c>User-Agent: kyberware-cli/&lt;version&gt;</c>, never
/// <c>Authorization</c>: the CLI is a public client. Forms are sent as <c>application/x-www-form-urlencoded</c>. A
/// body of up to 1 MiB is read and parsed as JSON at most 32 levels deep. Redirects are never followed.
/// </para>
/// <para>
/// With a verbose log every request gets one line, <c>&lt;METHOD&gt; &lt;host&gt;&lt;path&gt; → &lt;status&gt;
/// (&lt;ms&gt; ms)</c>, without the query and never with a form value: a form can carry a code, a verifier or a
/// token. A failure is a <see cref="CliException"/> with exit code <see cref="ExitCodes.ServerError"/>.
/// </para>
/// </remarks>
internal sealed class OidcHttp
{
    /// <summary>The hint for an identity provider that cannot be reached.</summary>
    public const string NetworkHint = "Check the network connection, then try again.";

    /// <summary>The hint for an answer of the identity provider outside the protocol.</summary>
    public const string LaterHint =
        "Try again later; if it keeps failing, ask the server operator to check the identity provider's address.";

    /// <summary>Why a request got no answer when the HTTP client's timeout ended it.</summary>
    public const string TimedOut = "the request timed out";

    /// <summary>Why a body could not be read to its end.</summary>
    private const string BrokeOff = "the connection closed before the response was complete";

    /// <summary>The media type every request accepts.</summary>
    private const string JsonMediaType = "application/json";

    /// <summary>The value of the <c>User-Agent</c> header.</summary>
    private static readonly string UserAgent = "kyberware-cli/" + CliApplication.ProductVersion;

    /// <summary>The HTTP client of the process; never disposed here.</summary>
    private readonly HttpClient _http;

    /// <summary>Receives one line per request, or <see langword="null"/>.</summary>
    private readonly Action<string>? _verboseLog;

    /// <summary>Creates the sender.</summary>
    /// <param name="http">The HTTP client of the process, which follows no redirects; the caller owns it.</param>
    /// <param name="verboseLog">Receives the <c>--verbose</c> line of every request, or <see langword="null"/>.</param>
    public OidcHttp(HttpClient http, Action<string>? verboseLog)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _verboseLog = verboseLog;
    }

    /// <summary>Reads a JSON object with <c>GET</c>, such as the discovery document.</summary>
    /// <param name="address">The absolute address.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The object, detached from the answer.</returns>
    /// <exception cref="CliException">
    /// No answer, a redirect, a status outside 2xx, or a body that is not a JSON object of at most 1 MiB (exit code
    /// <see cref="ExitCodes.ServerError"/>).
    /// </exception>
    public async Task<JsonElement> GetJsonAsync(Uri address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);

        Exchange exchange = await SendAsync(HttpMethod.Get, address, form: null, cancellationToken);
        int status = Answered(exchange, address, HttpMethod.Get);
        if (status is < 200 or >= 300)
        {
            throw StatusFailure(address, HttpMethod.Get.Method, status);
        }

        return ReadObject(exchange) ?? throw NotJson(address);
    }

    /// <summary>
    /// Sends a form with <c>POST</c> to the token or the device authorization endpoint. A 2xx answer with a JSON
    /// object, an error answer with a JSON <c>error</c>, and a 401 without one are answers.
    /// </summary>
    /// <param name="address">The absolute address of the endpoint.</param>
    /// <param name="form">The form fields, in order.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="CliException">
    /// No answer, a redirect, another status outside 2xx, or a 2xx body that is not a JSON object of at most 1 MiB
    /// (exit code <see cref="ExitCodes.ServerError"/>).
    /// </exception>
    public async Task<OidcFormAnswer> PostFormAsync(
        Uri address,
        IReadOnlyList<KeyValuePair<string, string>> form,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(form);

        Exchange exchange = await SendAsync(HttpMethod.Post, address, form, cancellationToken);
        int status = Answered(exchange, address, HttpMethod.Post);
        JsonElement? body = ReadObject(exchange);
        if (status is >= 200 and < 300)
        {
            return body is { } document ? new OidcFormAnswer(status, document) : throw NotJson(address);
        }

        if (body is { } error && OidcJson.String(error, "error") is { Length: > 0 })
        {
            return new OidcFormAnswer(status, error);
        }

        return status == 401 ? new OidcFormAnswer(status, null) : throw StatusFailure(address, HttpMethod.Post.Method, status);
    }

    /// <summary>
    /// Sends a form with <c>POST</c> whose answer body does not matter, such as a revocation (RFC 7009): any 2xx
    /// answer is done.
    /// </summary>
    /// <param name="address">The absolute address of the endpoint.</param>
    /// <param name="form">The form fields, in order.</param>
    /// <param name="cancellationToken">Cancels the request; a cancellation is thrown.</param>
    /// <returns>
    /// <see langword="null"/> for a 2xx answer; otherwise why it failed, as a lower-case phrase without a final
    /// period: the JSON <c>error</c> of the answer, <c>HTTP &lt;code&gt;</c>, or why no answer came.
    /// </returns>
    public async Task<string?> TryPostFormAsync(
        Uri address,
        IReadOnlyList<KeyValuePair<string, string>> form,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(form);

        Exchange exchange = await SendAsync(HttpMethod.Post, address, form, cancellationToken);
        if (exchange.Failure is { } failure)
        {
            return failure;
        }

        if (exchange.Status is >= 200 and < 300)
        {
            return null;
        }

        return ReadObject(exchange) is { } body && OidcJson.String(body, "error") is { Length: > 0 } error
            ? OidcText.Shown(error)
            : "HTTP " + exchange.Status.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The failure for an identity provider that sent no answer.</summary>
    /// <param name="address">The address of the request.</param>
    /// <param name="reason">Why, as a lower-case phrase without a final period.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.ServerError"/>).</returns>
    public static CliException Unreachable(Uri address, string reason)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(reason);
        return new CliException(
            "Cannot reach the identity provider at " + Host(address) + ": " + reason + ".",
            ExitCodes.ServerError,
            NetworkHint);
    }

    /// <summary>The failure for an answer with a status outside 2xx that the protocol does not cover.</summary>
    /// <param name="address">The address of the request.</param>
    /// <param name="method">The HTTP method of the request.</param>
    /// <param name="status">The status.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.ServerError"/>).</returns>
    public static CliException StatusFailure(Uri address, string method, int status)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(method);
        return new CliException(
            "The identity provider at " + Host(address) + " answered " + method + " " + PathOf(address) + " with HTTP "
                + status.ToString(CultureInfo.InvariantCulture) + ".",
            ExitCodes.ServerError,
            LaterHint);
    }

    /// <summary>The host of an address as messages name it: its IDN host, sanitized.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The host.</returns>
    public static string Host(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return TerminalText.Sanitize(address.IdnHost);
    }

    /// <summary>The absolute path of an address without its query, sanitized.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The path.</returns>
    private static string PathOf(Uri address) => TerminalText.Sanitize(address.AbsolutePath);

    /// <summary>The status of an exchange that got an answer; the failures of no answer and of a redirect are thrown.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="address">The address of the request.</param>
    /// <param name="method">The HTTP method of the request.</param>
    /// <returns>The status, not a redirect.</returns>
    /// <exception cref="CliException">No answer came, or the answer is a redirect (exit code <see cref="ExitCodes.ServerError"/>).</exception>
    private static int Answered(Exchange exchange, Uri address, HttpMethod method)
    {
        if (exchange.Failure is { } failure)
        {
            throw Unreachable(address, failure);
        }

        if (exchange.Status is >= 300 and < 400)
        {
            throw new CliException(
                "The identity provider at " + Host(address) + " answered " + method.Method + " " + PathOf(address)
                    + " with a redirect (HTTP " + exchange.Status.ToString(CultureInfo.InvariantCulture)
                    + "), which the CLI does not follow.",
                ExitCodes.ServerError,
                OidcText.AuthorityHint);
        }

        return exchange.Status;
    }

    /// <summary>The failure for a 2xx answer that is not a JSON object, or larger than 1 MiB.</summary>
    /// <param name="address">The address of the request.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.ServerError"/>).</returns>
    private static CliException NotJson(Uri address) =>
        new("The identity provider at " + Host(address) + " sent an answer that is not valid JSON.", ExitCodes.ServerError, LaterHint);

    /// <summary>The body of an exchange as a JSON object.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <returns>The object, or <see langword="null"/> when the body is too large, not JSON or not an object.</returns>
    private static JsonElement? ReadObject(Exchange exchange)
    {
        if (exchange.Body is not { Length: > 0 } body || exchange.TooLarge)
        {
            return null;
        }

        try
        {
            JsonElement element = JsonElement.Parse(body.AsSpan(), OidcJson.DocumentOptions);
            return OidcJson.IsObject(element) ? element : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Sends one request and reads its body, up to one byte more than the limit.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="address">The absolute address.</param>
    /// <param name="form">The form fields, or <see langword="null"/> for a request without a body.</param>
    /// <param name="cancellationToken">Cancels the request; a cancellation is thrown, a timeout is not.</param>
    /// <returns>The status and body, or why no answer came.</returns>
    private async Task<Exchange> SendAsync(
        HttpMethod method,
        Uri address,
        IReadOnlyList<KeyValuePair<string, string>>? form,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, address);
        if (form is not null)
        {
            request.Content = new FormUrlEncodedContent(
                form.Select(field => new KeyValuePair<string?, string?>(field.Key, field.Value)));
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(JsonMediaType));
        _ = request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        string line = method.Method + " " + Host(address) + PathOf(address);
        long started = Stopwatch.GetTimestamp();
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            string reason = KyberwareApiClient.DescribeFailure(exception);
            Log(line + " → failed: " + reason + " (" + Elapsed(started) + " ms)");
            return new Exchange(0, null, TooLarge: false, reason);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log(line + " → timed out (" + Elapsed(started) + " ms)");
            return new Exchange(0, null, TooLarge: false, TimedOut);
        }

        using (response)
        {
            int status = (int)response.StatusCode;
            Log(line + " → " + status.ToString(CultureInfo.InvariantCulture) + " (" + Elapsed(started) + " ms)");

            // The client's timeout covers the headers only; the body gets the same limit of its own.
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(_http.Timeout);
            try
            {
                (byte[] body, bool tooLarge) = await ReadBodyAsync(response.Content, limit.Token);
                return new Exchange(status, body, tooLarge, null);
            }
            catch (HttpRequestException exception)
            {
                return new Exchange(status, null, TooLarge: false, KyberwareApiClient.DescribeFailure(exception));
            }
            catch (IOException)
            {
                return new Exchange(status, null, TooLarge: false, BrokeOff);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new Exchange(status, null, TooLarge: false, TimedOut);
            }
        }
    }

    /// <summary>Reads a body up to <see cref="OidcConstants.MaxDocumentBytes"/> and one byte more.</summary>
    /// <param name="content">The content.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The bytes read, and whether the body is larger than the limit.</returns>
    private static async Task<(byte[] Body, bool TooLarge)> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        using MemoryStream copy = new();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
        {
            copy.Write(chunk, 0, read);
            if (copy.Length > OidcConstants.MaxDocumentBytes)
            {
                return ([], true);
            }
        }

        return (copy.ToArray(), false);
    }

    /// <summary>Milliseconds since a <see cref="Stopwatch"/> timestamp, as text.</summary>
    /// <param name="started">The timestamp.</param>
    /// <returns>The elapsed milliseconds, rounded down.</returns>
    private static string Elapsed(long started) =>
        ((long)Stopwatch.GetElapsedTime(started).TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

    /// <summary>Writes a line to the verbose log, when there is one.</summary>
    /// <param name="line">The line, without a value of the request.</param>
    private void Log(string line) => _verboseLog?.Invoke(line);

    /// <summary>One request: its status and body, or why no answer came.</summary>
    /// <param name="Status">The HTTP status, or 0 without an answer.</param>
    /// <param name="Body">The body read, or <see langword="null"/>.</param>
    /// <param name="TooLarge">Whether the body is larger than <see cref="OidcConstants.MaxDocumentBytes"/>.</param>
    /// <param name="Failure">Why no answer came, as a lower-case phrase without a final period, or <see langword="null"/>.</param>
    private sealed record Exchange(int Status, byte[]? Body, bool TooLarge, string? Failure);
}
