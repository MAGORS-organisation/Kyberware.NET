using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

/// <summary>
/// An in-process stand-in for the Kyberware server: records every request and answers with the
/// response the test supplies.
/// </summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

    /// <summary>Answers every request with the response the function builds.</summary>
    public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : this((request, _) => Task.FromResult(respond(request)))
    {
    }

    /// <summary>Answers every request asynchronously; the function may also throw or wait.</summary>
    public FakeHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        _respond = respond;
    }

    /// <summary>
    /// Whether an answer of the management API names the API, as each server does since <c>1.0.0-b1</c>. An answer without
    /// the header comes from an older server, from a proxy or from a wrong address.
    /// </summary>
    public bool NamesItsApi { get; set; } = true;

    /// <summary>The requests seen so far, in order.</summary>
    public List<CapturedRequest> Requests { get; } = [];

    /// <summary>The only request seen so far.</summary>
    public CapturedRequest SingleRequest => Assert.Single(Requests);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        CapturedRequest captured = new(
            request.Method,
            request.RequestUri!,
            headers,
            request.Content?.Headers.ContentType?.ToString(),
            body);

        // Locked: a command may send requests from several threads, as watch does with its background reads.
        lock (Requests)
        {
            Requests.Add(captured);
        }

        HttpResponseMessage response = await _respond(request, cancellationToken);
        if (NamesItsApi && request.RequestUri!.AbsolutePath.Contains("/api/v1/", StringComparison.Ordinal))
        {
            _ = response.Headers.TryAddWithoutValidation(ManagementApiVersion.Header, ManagementApiVersion.Value);
        }

        return response;
    }
}
