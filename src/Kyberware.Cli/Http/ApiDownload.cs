using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Http;

/// <summary>
/// The answer of a <c>GET</c> whose body is streamed rather than read as JSON: a report or an export
/// to save, or an event stream. The body is open until the download is disposed.
/// </summary>
/// <remarks>
/// The request goes through <see cref="KyberwareApiClient.SendRawAsync"/>, so it carries the
/// credential, the <c>User-Agent</c> and the <c>--verbose</c> line of every request, and a status
/// outside 2xx becomes a <see cref="KyberwareApiException"/> as for every other request. The client's
/// timeout covers the wait for the response headers only; the body has no total time limit, so the
/// caller limits how long it may stay silent (<see cref="LocalFiles.CopyStreamAsync"/>).
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The download is IAsyncDisposable: its body is read asynchronously and closed with DisposeAsync.")]
internal sealed class ApiDownload : IAsyncDisposable
{
    /// <summary>The answer, kept open for its body.</summary>
    private readonly HttpResponseMessage _response;

    /// <summary>Creates the download over an answer with a 2xx status.</summary>
    /// <param name="response">The answer.</param>
    /// <param name="body">Its body stream.</param>
    private ApiDownload(HttpResponseMessage response, Stream body)
    {
        _response = response;
        Body = body;
        MediaType = response.Content.Headers.ContentType?.MediaType;
        Length = response.Content.Headers.ContentLength;
        ServerDate = response.Headers.Date;
        SuggestedName = ReadSuggestedName(response);
    }

    /// <summary>The body, read as it arrives.</summary>
    public Stream Body { get; }

    /// <summary>The media type of the body without its parameters, for example <c>text/csv</c>, or <see langword="null"/>.</summary>
    public string? MediaType { get; }

    /// <summary>The length the server declared for the body, or <see langword="null"/> when it declared none.</summary>
    public long? Length { get; }

    /// <summary>The <c>Date</c> header of the answer: the server's clock when it answered, or <see langword="null"/>.</summary>
    public DateTimeOffset? ServerDate { get; }

    /// <summary>
    /// The file name the server suggested in <c>Content-Disposition</c> (<c>filename*</c>, else
    /// <c>filename</c>), as sent; <see langword="null"/> without one. Never shown and never used as it is:
    /// see <see cref="FileName(string)"/>.
    /// </summary>
    public string? SuggestedName { get; }

    /// <summary>Sends a <c>GET</c> and returns the answer with its body still to read.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="path">The path below the server address, for example <c>/api/v1/analytics/export</c>.</param>
    /// <param name="query">
    /// Query parameters, sent in the dictionary's order with names and values escaped; entries whose
    /// value is <see langword="null"/> are left out. <see langword="null"/> for none.
    /// </param>
    /// <param name="accept">The <c>Accept</c> header, for example <c>text/csv, application/problem+json</c>.</param>
    /// <param name="cancellationToken">Cancels the request; the body is read with the caller's own token.</param>
    /// <param name="retryOnRateLimit">Whether to wait out a rate limit, as in <see cref="KyberwareApiClient.GetAsync{T}"/>.</param>
    /// <returns>The download, which the caller disposes.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">The server could not be reached, or it redirected the request.</exception>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The answer belongs to the returned download, which disposes it; it is disposed here when that fails.")]
    public static async Task<ApiDownload> GetAsync(
        KyberwareApiClient api,
        string path,
        IReadOnlyDictionary<string, string?>? query,
        string accept,
        CancellationToken cancellationToken,
        bool retryOnRateLimit = false)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(accept);

        HttpResponseMessage response;
        if (retryOnRateLimit)
        {
            response = await api.SendRawWithWaitAsync(Request, cancellationToken);
        }
        else
        {
            using HttpRequestMessage request = Request();
            response = await api.SendRawAsync(request, cancellationToken);
        }

        try
        {
            Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new ApiDownload(response, body);
        }
        catch
        {
            response.Dispose();
            throw;
        }

        HttpRequestMessage Request()
        {
            HttpRequestMessage request = new(HttpMethod.Get, new Uri(Target(path, query), UriKind.Relative));
            _ = request.Headers.TryAddWithoutValidation("Accept", accept);
            return request;
        }
    }

    /// <summary>The suggested name when it is safe to save under (<see cref="LocalFiles.SafeFileName"/>).</summary>
    /// <param name="extension">The extension the command expects, for example <c>.zip</c>.</param>
    /// <returns>The name, or <see langword="null"/> when there is none or it is not safe.</returns>
    public string? FileName(string extension) => LocalFiles.SafeFileName(SuggestedName, extension);

    /// <summary>Closes the body and the answer.</summary>
    /// <returns>A task that completes when both are closed.</returns>
    public async ValueTask DisposeAsync()
    {
        await Body.DisposeAsync();
        _response.Dispose();
    }

    /// <summary>The path and query of the request, escaped as <see cref="KyberwareApiClient.GetAsync{T}"/> escapes them.</summary>
    /// <param name="path">The path below the server address.</param>
    /// <param name="query">The query parameters, or <see langword="null"/>.</param>
    /// <returns>The relative URI text.</returns>
    private static string Target(string path, IReadOnlyDictionary<string, string?>? query)
    {
        StringBuilder builder = new();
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

        return builder.ToString();
    }

    /// <summary>The file name of <c>Content-Disposition</c>: <c>filename*</c>, else <c>filename</c>, without quotes.</summary>
    /// <param name="response">The answer.</param>
    /// <returns>The name, or <see langword="null"/> when the answer suggests none.</returns>
    private static string? ReadSuggestedName(HttpResponseMessage response)
    {
        ContentDispositionHeaderValue? disposition = response.Content.Headers.ContentDisposition;
        string? name = disposition?.FileNameStar;
        if (string.IsNullOrEmpty(name))
        {
            name = disposition?.FileName;
        }

        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        // The quoted form of filename keeps its quotes in some versions of the header parser.
        return name.Length >= 2 && name[0] == '"' && name[^1] == '"' ? name[1..^1] : name;
    }
}
