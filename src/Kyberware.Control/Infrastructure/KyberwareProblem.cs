using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Every error the control plane returns, as an RFC 9457 problem document.
/// </summary>
/// <remarks>
/// <para>
/// The <c>type</c> member always comes from <see cref="ProblemCodes"/>. Those strings are part of
/// the public contract — integrators branch on them — which is why nothing here composes a type URI
/// on the fly.
/// </para>
/// <para>
/// All documents go through <see cref="WriteAsync"/>, also those of the SDK routes, of an unhandled exception and of the
/// framework (<see cref="KyberwareProblemWriter"/>). So each of them has the same members, and a client gets it whatever its
/// <c>Accept</c> header says: for a browser that asks for HTML, the document is still the most useful answer.
/// </para>
/// </remarks>
public static class KyberwareProblem
{
    /// <summary>Media type of an RFC 9457 problem document.</summary>
    public const string ContentType = "application/problem+json";

    /// <summary>
    /// The most members in <c>errors</c>. Each item of a long list can be wrong, and with an error for each of them, the answer would
    /// be many times as long as the request. With an <c>Idempotency-Key</c>, the control plane also stores the answer.
    /// </summary>
    private const int MaxErrors = 100;

    /// <summary>Builds a problem result with a caller-chosen status and type.</summary>
    /// <param name="statusCode">HTTP status code.</param>
    /// <param name="type">Problem type from <see cref="ProblemCodes"/>.</param>
    /// <param name="title">Short, stable, human-readable summary.</param>
    /// <param name="detail">Explanation of this occurrence.</param>
    /// <param name="extensions">Additional members, for example the validation error map.</param>
    /// <returns>A result that writes the document.</returns>
    public static IResult Create(
        int statusCode,
        string type,
        string title,
        string? detail = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
    {
        ProblemDetails details = new()
        {
            Status = statusCode,
            Type = type,
            Title = title,
            Detail = detail,
        };

        if (extensions is not null)
        {
            foreach (KeyValuePair<string, object?> extension in extensions)
            {
                details.Extensions[extension.Key] = extension.Value;
            }
        }

        return new KyberwareProblemResult(details);
    }

    /// <summary>The request body or query failed validation.</summary>
    /// <param name="errors">Field path to messages.</param>
    /// <param name="detail">Optional summary. For one message, the default is this message.</param>
    /// <returns>A 400 problem document carrying an <c>errors</c> member.</returns>
    public static IResult Validation(
        IReadOnlyDictionary<string, string[]> errors,
        string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(errors);

        return Create(
            StatusCodes.Status400BadRequest,
            ProblemCodes.ValidationFailed,
            "The request failed validation.",
            detail ?? (errors.Count == 1 ? errors.Values.First().FirstOrDefault() : null),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [ProblemMembers.Errors] = errors,
            });
    }

    /// <summary>The request body or query failed validation on a single field.</summary>
    /// <param name="field">Field path, for example <c>routing_rules[0].then.url</c>.</param>
    /// <param name="message">What is wrong with it.</param>
    /// <returns>A 400 problem document.</returns>
    public static IResult Validation(string field, string message) =>
        Validation(
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] },
            message);

    /// <summary>
    /// The addressed object does not exist, is not the caller's, or has been withdrawn.
    /// </summary>
    /// <param name="detail">What was not found, in terms that reveal nothing about other tenants.</param>
    /// <returns>A 404 problem document.</returns>
    /// <remarks>
    /// There is deliberately no "belongs to another tenant" answer. A foreign identifier is filtered
    /// out by the tenant query filter before any handler sees it, so it arrives here as an ordinary
    /// miss — which is exactly the right response, reached by construction rather than by
    /// a special case somebody could forget.
    /// </remarks>
    public static IResult NotFound(string detail) =>
        Create(
            StatusCodes.Status404NotFound,
            ProblemCodes.NotFound,
            "The requested resource does not exist.",
            detail);

    /// <summary>The credential is missing, malformed or expired.</summary>
    /// <param name="detail">Why the credential was refused, without echoing it.</param>
    /// <returns>A 401 problem document.</returns>
    public static IResult Unauthorized(string detail) =>
        Create(
            StatusCodes.Status401Unauthorized,
            ProblemCodes.Unauthorized,
            "Authentication is required.",
            detail);

    /// <summary>The credential is valid but lacks the role or scope this operation needs.</summary>
    /// <param name="detail">Which capability is missing.</param>
    /// <returns>A 403 problem document.</returns>
    /// <remarks>
    /// This answer is only ever given about a capability, never about ownership. "You may not create
    /// links" is a 403; "this link is not yours" is a 404.
    /// </remarks>
    public static IResult Forbidden(string detail) =>
        Create(
            StatusCodes.Status403Forbidden,
            ProblemCodes.Forbidden,
            "The credential lacks the required scope.",
            detail);

    /// <summary>A conflicting state prevents the write.</summary>
    /// <param name="type">Problem type from <see cref="ProblemCodes"/>.</param>
    /// <param name="title">Short summary.</param>
    /// <param name="detail">Explanation.</param>
    /// <returns>A 409 problem document.</returns>
    public static IResult Conflict(string type, string title, string detail) =>
        Create(StatusCodes.Status409Conflict, type, title, detail);

    /// <summary>A dependency the request needs is not available.</summary>
    /// <param name="detail">Which dependency, and what the caller can do about it.</param>
    /// <returns>A 503 problem document.</returns>
    /// <remarks>
    /// Used where a missing dependency would otherwise weaken a security decision — a target URL that
    /// cannot be checked against the reputation feed is refused rather than accepted unchecked.
    /// </remarks>
    public static IResult DependencyUnavailable(string detail) =>
        Create(
            StatusCodes.Status503ServiceUnavailable,
            ProblemCodes.DependencyUnavailable,
            "A required dependency is unavailable.",
            detail);

    /// <summary>A rate limit was exceeded.</summary>
    /// <param name="retryAfterSeconds">Seconds to put into <c>Retry-After</c>.</param>
    /// <param name="detail">Which limit was hit.</param>
    /// <returns>A 429 problem document.</returns>
    public static IResult RateLimited(int retryAfterSeconds, string detail) =>
        new KyberwareProblemResult(
            new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Type = ProblemCodes.RateLimited,
                Title = "Too many requests.",
                Detail = detail,
            },
            retryAfterSeconds);

    /// <summary>The document of a status that has no document yet.</summary>
    /// <param name="status">The HTTP status code.</param>
    /// <returns>A result that writes the document.</returns>
    internal static IResult ForStatus(int status) => new KyberwareProblemResult(new ProblemDetails { Status = status });

    /// <summary>Writes a document, whatever the client accepts.</summary>
    /// <param name="http">The request. The status of its response is set already.</param>
    /// <param name="problem">The document.</param>
    /// <returns>A task that completes when the document is written.</returns>
    internal static Task WriteAsync(HttpContext http, ProblemDetails problem)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(problem);

        Complete(http, problem);

        // The type of the object, because the framework has its errors in a type of its own.
        return http.Response.WriteAsJsonAsync(problem, problem.GetType(), options: null, contentType: ContentType);
    }

    /// <summary>Makes each document the same, also one that the framework made.</summary>
    private static void Complete(HttpContext http, ProblemDetails problem)
    {
        // The OpenAPI document promises the header, so that a client never has to guess how long it waits.
        if (http.Response.Headers.RetryAfter.Count == 0 && RetryAfterSeconds(http.Response.StatusCode) is { } seconds)
        {
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        // The trace identifier is what turns "it returned 500" into a log query. Nothing else is added: a caller
        // without a credential can get this document, so it has no header value and no address.
        problem.Extensions.Remove("traceId");
        problem.Extensions[ProblemMembers.TraceId] = http.TraceIdentifier;

        if (problem.Extensions.TryGetValue(ProblemMembers.Errors, out object? found)
            && found is IReadOnlyDictionary<string, string[]> { Count: > MaxErrors } all)
        {
            problem.Extensions[ProblemMembers.Errors] = all.Take(MaxErrors).ToDictionary(StringComparer.Ordinal);
        }

        if (problem.Type?.StartsWith(ProblemCodes.Base, StringComparison.Ordinal) == true)
        {
            // A client of the management API finds each reason in the same place, also a reason that names no member.
            if (problem.Type == ProblemCodes.ValidationFailed
                && ManagementApi.Owns(http.Request)
                && !problem.Extensions.ContainsKey(ProblemMembers.Errors))
            {
                problem.Extensions[ProblemMembers.Errors] = new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    [BodyErrors.Body] = [problem.Detail ?? "The control plane cannot use the body."],
                };
            }

            return;
        }

        int status = problem.Status ??= http.Response.StatusCode;
        (problem.Type, problem.Title, problem.Detail) = Default(status);

        if (status == StatusCodes.Status400BadRequest)
        {
            Dictionary<string, string[]> errors = BodyErrors.From(problem);

            if (problem is HttpValidationProblemDetails validation)
            {
                validation.Errors = errors;
            }
            else
            {
                problem.Extensions[ProblemMembers.Errors] = errors;
            }
        }
    }

    /// <summary>The time until a new attempt makes sense, when the cause of the error does not know a better one.</summary>
    private static int? RetryAfterSeconds(int status) => status switch
    {
        // The longest period of a normal rate limit.
        StatusCodes.Status429TooManyRequests => 60,

        // A database that restarts, or its replacement, is usually there again after some seconds.
        StatusCodes.Status503ServiceUnavailable => 5,
        _ => null,
    };

    private static (string Type, string Title, string? Detail) Default(int status) => status switch
    {
        StatusCodes.Status400BadRequest =>
            (ProblemCodes.ValidationFailed, "The request failed validation.", null),
        StatusCodes.Status401Unauthorized =>
            (ProblemCodes.Unauthorized, "Unauthorized", null),
        StatusCodes.Status403Forbidden =>
            (ProblemCodes.Forbidden, "Forbidden", null),
        StatusCodes.Status404NotFound =>
            (ProblemCodes.NotFound, "Not Found", null),
        StatusCodes.Status405MethodNotAllowed =>
            (ProblemCodes.MethodNotAllowed, "Method Not Allowed", "The Allow header has the methods that this path accepts."),
        StatusCodes.Status413PayloadTooLarge =>
            (ProblemCodes.PayloadTooLarge, "Content Too Large", "The body is larger than this route accepts."),
        StatusCodes.Status415UnsupportedMediaType =>
            (ProblemCodes.UnsupportedMediaType, "Unsupported Media Type", "Send the body with a Content-Type that this route accepts."),
        StatusCodes.Status429TooManyRequests =>
            (ProblemCodes.RateLimited, "Too Many Requests", null),
        StatusCodes.Status503ServiceUnavailable =>
            (ProblemCodes.DependencyUnavailable, "Service Unavailable", null),
        >= StatusCodes.Status500InternalServerError =>
            (ProblemCodes.InternalError, "Internal Server Error", "The request was not completed. trace_id finds the cause in the log of the server."),
        _ => ("about:blank", Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status), null),
    };

    /// <summary>A problem document as the result of a handler.</summary>
    private sealed class KyberwareProblemResult : IResult, IStatusCodeHttpResult
    {
        private readonly ProblemDetails _details;
        private readonly int? _retryAfterSeconds;

        internal KyberwareProblemResult(ProblemDetails details, int? retryAfterSeconds = null)
        {
            _details = details;
            _retryAfterSeconds = retryAfterSeconds;
        }

        /// <inheritdoc />
        public int? StatusCode => _details.Status;

        /// <inheritdoc />
        public Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);

            httpContext.Response.StatusCode = _details.Status ?? StatusCodes.Status500InternalServerError;

            if (_retryAfterSeconds is int retryAfter)
            {
                httpContext.Response.Headers.RetryAfter =
                    retryAfter.ToString(CultureInfo.InvariantCulture);
            }

            return WriteAsync(httpContext, _details);
        }
    }
}

/// <summary>Writes the documents of the framework as the control plane writes its own.</summary>
/// <remarks>
/// The framework finds, for example, a body that it cannot read. Its own writer refuses a client that does not accept JSON.
/// Such a client would get only the status, and the member with the error would be lost.
/// </remarks>
internal sealed class KyberwareProblemWriter : IProblemDetailsWriter
{
    /// <inheritdoc />
    public bool CanWrite(ProblemDetailsContext context) => true;

    /// <inheritdoc />
    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return new ValueTask(KyberwareProblem.WriteAsync(context.HttpContext, context.ProblemDetails));
    }
}
