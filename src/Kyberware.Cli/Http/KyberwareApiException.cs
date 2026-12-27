using System.Globalization;

namespace Kyberware.Cli.Http;

/// <summary>
/// The Kyberware server answered a request with a status outside the 2xx range.
/// </summary>
/// <remarks>
/// <see cref="ProblemTranslator"/> turns the exception into the English message, hint and exit code
/// shown to the user. The message of the exception itself names only the method, the path, the
/// status and the problem type; it never carries a credential or a header value.
/// </remarks>
internal sealed class KyberwareApiException : Exception
{
    /// <summary>Creates the exception for a failed request.</summary>
    /// <param name="method">The HTTP method of the request, for example <c>GET</c>.</param>
    /// <param name="path">The request path without the query, for example <c>/api/v1/tenants/me</c>.</param>
    /// <param name="statusCode">The HTTP status code of the answer.</param>
    /// <param name="problem">The problem document of the answer, or <see langword="null"/> when there was none.</param>
    /// <param name="retryAfter">The wait the <c>Retry-After</c> header asked for, or <see langword="null"/>.</param>
    /// <param name="serverDate">The <c>Date</c> header of the answer, or <see langword="null"/> when it had none.</param>
    public KyberwareApiException(
        string method,
        string path,
        int statusCode,
        ApiProblem? problem,
        TimeSpan? retryAfter,
        DateTimeOffset? serverDate = null)
        : base(Describe(method, path, statusCode, problem))
    {
        Method = method;
        Path = path;
        StatusCode = statusCode;
        Problem = problem;
        RetryAfter = retryAfter;
        ServerDate = serverDate;
    }

    /// <summary>Creates the exception with no request details.</summary>
    public KyberwareApiException()
        : this("The Kyberware server refused the request.")
    {
    }

    /// <summary>Creates the exception with a caller supplied message and no request details.</summary>
    /// <param name="message">The message.</param>
    public KyberwareApiException(string message)
        : base(message)
    {
        Method = string.Empty;
        Path = string.Empty;
    }

    /// <summary>Creates the exception with a caller supplied message, the cause and no request details.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public KyberwareApiException(string message, Exception innerException)
        : base(message, innerException)
    {
        Method = string.Empty;
        Path = string.Empty;
    }

    /// <summary>The HTTP status code of the answer.</summary>
    public int StatusCode { get; }

    /// <summary>The problem document of the answer, or <see langword="null"/> when the body held none.</summary>
    public ApiProblem? Problem { get; }

    /// <summary>
    /// Whether the server does not have the path of the request: a 404 with the <c>reason</c> <c>unknown_path</c>. The
    /// server then runs a different version, and nothing is known about the object that the path names.
    /// </summary>
    public bool IsUnknownPath => StatusCode == 404 && Problem?.GetExtensionString("reason") == "unknown_path";

    /// <summary>Whether the object that the request names does not exist: a 404 that is not <see cref="IsUnknownPath"/>.</summary>
    public bool IsNotFound => StatusCode == 404 && !IsUnknownPath;

    /// <summary>The wait the <c>Retry-After</c> header asked for, or <see langword="null"/> when it was absent.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>
    /// The server's clock when it answered: the <c>Date</c> header of the answer, or <see langword="null"/> when it
    /// had none or the exception carries no request details.
    /// </summary>
    public DateTimeOffset? ServerDate { get; }

    /// <summary>The HTTP method of the request, for example <c>GET</c>.</summary>
    public string Method { get; }

    /// <summary>The request path without the query, for example <c>/api/v1/tenants/me</c>.</summary>
    public string Path { get; }

    /// <summary>Builds the exception message from the request line and the answer.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The request path.</param>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <param name="problem">The problem document, if any.</param>
    /// <returns>The message.</returns>
    private static string Describe(string method, string path, int statusCode, ApiProblem? problem) =>
        problem?.Type is { Length: > 0 } type
            ? string.Create(CultureInfo.InvariantCulture, $"{method} {path} failed with HTTP status {statusCode} ({type}).")
            : string.Create(CultureInfo.InvariantCulture, $"{method} {path} failed with HTTP status {statusCode}.");
}
