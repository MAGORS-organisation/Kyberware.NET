using System.Diagnostics;
using System.Globalization;

namespace Kyberware.Cli.Http;

/// <summary>
/// Fetches a public resource outside the control-plane API, such as the QR image the edge serves at
/// <c>https://&lt;host&gt;/&lt;slug&gt;/qr</c>, without any credential.
/// </summary>
/// <remarks>
/// <para>
/// The request carries <c>User-Agent: kyberware-cli/&lt;version&gt;</c> and the <c>Accept</c> the
/// caller names, and never an <c>Authorization</c> or <c>X-Api-Key</c> header: the edge is a different
/// service, possibly at an address the user typed, and must never see an API key. Only <c>http</c> and
/// <c>https</c> addresses without user information are fetched.
/// </para>
/// <para>
/// Every status is returned as a <see cref="DownloadResult"/>; a redirect is not followed. A body
/// larger than the limit, or no answer at all, is a <see cref="CliException"/> with exit code
/// <see cref="ExitCodes.ServerError"/>. When no answer arrived, the exception's
/// <see cref="Exception.InnerException"/> is the cause (an <see cref="HttpRequestException"/>, an
/// <see cref="IOException"/> for a body that broke off, or a <see cref="TimeoutException"/>), so a
/// caller can add a hint of its own; the size failure has no inner exception.
/// </para>
/// </remarks>
internal sealed class AnonymousDownloader
{
    /// <summary>One mebibyte, for the size message.</summary>
    private const long Mebibyte = 1024 * 1024;

    /// <summary>The value of the <c>User-Agent</c> header.</summary>
    private static readonly string UserAgent = "kyberware-cli/" + CliApplication.ProductVersion;

    /// <summary>The HTTP client; owned by the caller.</summary>
    private readonly HttpClient _http;

    /// <summary>Receives one line per request when verbose output is on.</summary>
    private readonly Action<string>? _verboseLog;

    /// <summary>Creates the downloader.</summary>
    /// <param name="http">
    /// The HTTP client used to send requests; the caller owns and disposes it. It must not follow
    /// redirects and must carry no default credential header.
    /// </param>
    /// <param name="verboseLog">
    /// Receives a line such as <c>GET /autumn/qr → 200 (35 ms)</c> for every request, or
    /// <see langword="null"/>.
    /// </param>
    public AnonymousDownloader(HttpClient http, Action<string>? verboseLog = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _verboseLog = verboseLog;
    }

    /// <summary>Fetches a resource with <c>GET</c>.</summary>
    /// <param name="url">The absolute <c>http</c> or <c>https</c> address, without user information.</param>
    /// <param name="hostHeader">
    /// The <c>Host</c> header to send instead of the address's own host, for example the link host
    /// when <paramref name="url"/> names a local test setup; <see langword="null"/> for the address's host.
    /// </param>
    /// <param name="accept">The <c>Accept</c> header, for example <c>image/png</c>.</param>
    /// <param name="maxBytes">The largest body accepted, in bytes.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The status, media type, body, problem document and <c>Retry-After</c> of the answer.</returns>
    /// <exception cref="CliException">
    /// The address is not an <c>http</c> or <c>https</c> address without user information (exit code
    /// <see cref="ExitCodes.Usage"/>); the answer is larger than <paramref name="maxBytes"/>
    /// (<c>The answer from &lt;host&gt; is larger than &lt;n&gt; MiB.</c>) or no answer arrived
    /// (<c>Cannot reach &lt;host&gt;: &lt;reason&gt;.</c>), both with exit code <see cref="ExitCodes.ServerError"/>.
    /// </exception>
    public async Task<DownloadResult> GetAsync(
        Uri url,
        string? hostHeader,
        string accept,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(accept);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(url.UserInfo))
        {
            // The address is not repeated: user information may hold a password.
            throw new CliException(
                "The address must be an absolute http or https URL without a user name or password.",
                ExitCodes.Usage);
        }

        string host = url.Authority;
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = null;
        _ = request.Headers.Remove("X-Api-Key");
        _ = request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        _ = request.Headers.TryAddWithoutValidation("Accept", accept);
        if (!string.IsNullOrWhiteSpace(hostHeader))
        {
            request.Headers.Host = hostHeader.Trim();
        }

        string target = url.PathAndQuery;
        long started = Stopwatch.GetTimestamp();
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            string reason = KyberwareApiClient.DescribeFailure(exception);
            Log(string.Create(CultureInfo.InvariantCulture, $"GET {target} → failed: {reason} ({ElapsedMilliseconds(started)} ms)"));
            throw Unreachable(host, reason, exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            Log(string.Create(CultureInfo.InvariantCulture, $"GET {target} → timed out ({ElapsedMilliseconds(started)} ms)"));
            throw Unreachable(host, "the request timed out", new TimeoutException("The request timed out.", exception));
        }

        using (response)
        {
            Log(string.Create(
                CultureInfo.InvariantCulture,
                $"GET {target} → {(int)response.StatusCode} ({ElapsedMilliseconds(started)} ms)"));

            byte[] body = await ReadBodyAsync(response.Content, host, maxBytes, cancellationToken);
            int status = (int)response.StatusCode;
            return new DownloadResult(
                status,
                response.Content.Headers.ContentType?.MediaType,
                body,
                status >= 400 ? ApiProblem.TryParse(body) : null,
                KyberwareApiClient.ReadRetryAfter(response.Headers, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>Reads a body of at most <paramref name="maxBytes"/> bytes.</summary>
    /// <param name="content">The content of the answer.</param>
    /// <param name="host">The host, for the messages.</param>
    /// <param name="maxBytes">The largest body accepted.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The body.</returns>
    /// <exception cref="CliException">The body is too large, or the connection broke off.</exception>
    private static async Task<byte[]> ReadBodyAsync(HttpContent content, string host, long maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long declared && declared > maxBytes)
        {
            throw TooLarge(host, maxBytes);
        }

        try
        {
            await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
            using MemoryStream copy = new();
            byte[] chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
            {
                if (copy.Length + read > maxBytes)
                {
                    throw TooLarge(host, maxBytes);
                }

                copy.Write(chunk.AsSpan(0, read));
            }

            return copy.ToArray();
        }
        catch (HttpRequestException exception)
        {
            throw Unreachable(host, KyberwareApiClient.DescribeFailure(exception), exception);
        }
        catch (IOException exception)
        {
            throw Unreachable(host, "the connection closed before the response was complete", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw Unreachable(host, "the request timed out", new TimeoutException("The request timed out.", exception));
        }
    }

    /// <summary>The exception for an answer that is larger than the limit.</summary>
    /// <param name="host">The host.</param>
    /// <param name="maxBytes">The limit in bytes.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    private static CliException TooLarge(string host, long maxBytes) =>
        new(
            string.Create(
                CultureInfo.InvariantCulture,
                $"The answer from {host} is larger than {FormatMebibytes(maxBytes)} MiB."),
            ExitCodes.ServerError);

    /// <summary>The exception for a request that got no answer.</summary>
    /// <param name="host">The host.</param>
    /// <param name="reason">Why, as a lower-case phrase without a final period.</param>
    /// <param name="cause">The underlying failure.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    private static CliException Unreachable(string host, string reason, Exception cause) =>
        new("Cannot reach " + host + ": " + reason + ".", ExitCodes.ServerError, null, cause);

    /// <summary>A size in mebibytes for a message: whole numbers without decimals, others with up to two.</summary>
    /// <param name="bytes">The size in bytes.</param>
    /// <returns>The number, for example <c>10</c> or <c>0.5</c>.</returns>
    private static string FormatMebibytes(long bytes) =>
        ((decimal)bytes / Mebibyte).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Writes one line to the verbose log, when there is one.</summary>
    /// <param name="line">The line.</param>
    private void Log(string line) => _verboseLog?.Invoke(line);

    /// <summary>Milliseconds since a <see cref="Stopwatch"/> timestamp, rounded down.</summary>
    /// <param name="started">The timestamp.</param>
    /// <returns>The elapsed milliseconds.</returns>
    private static long ElapsedMilliseconds(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
