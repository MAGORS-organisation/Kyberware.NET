using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Kyberware.Control.Features.Shared;

/// <summary>
/// Makes a write replayable through the <c>Idempotency-Key</c> header.
/// </summary>
/// <remarks>
/// <para>
/// A client that times out on <c>POST /api/v1/links</c> has no way to know whether the link was
/// created. Retrying without a key creates a second one; not retrying may lose the first. The
/// header resolves that: the first attempt reserves the key, and a retry carrying the same key and
/// the same body is answered with the stored response instead of running again.
/// </para>
/// <para>
/// The body hash is what makes the mechanism trustworthy rather than merely convenient. The same
/// key with a different body is a client bug — two different requests sharing one key — and
/// replaying the first response would hide it, so it is answered with
/// <see cref="ProblemCodes.IdempotencyConflict"/>. The hash covers the method and the route pattern
/// as well as the bytes, so one key reused across two endpoints conflicts rather than replaying the
/// wrong resource.
/// </para>
/// <para>
/// The header is honoured, not required. A caller that does not send one gets ordinary
/// at-most-once-per-request semantics, which is what every interactive client already expects; the
/// key is the tool a machine client reaches for when it retries.
/// </para>
/// <para>
/// Only responses below 500 are stored. A request that failed because a dependency was unavailable
/// must stay retryable, so the reservation is released rather than completed, and the very next
/// attempt with the same key proceeds normally.
/// </para>
/// <para>
/// An endpoint that issues a credential is marked <see cref="IdempotentReplay.NeverReplayOneTimeSecret"/>.
/// Its success response carries a secret that is shown exactly once and stored nowhere else, so
/// storing that response for replay would keep the secret in plain text in
/// <c>idempotency_records</c> for the whole retention window. For such an endpoint only the
/// credential's <c>id</c> and <c>prefix</c> are stored, never the response itself, and a retry of a
/// request that succeeded is refused with <see cref="ProblemCodes.IdempotencyConflict"/> (reason
/// <c>one_time_secret</c>) naming the credential that was issued. The retry still does not issue a
/// second credential.
/// </para>
/// <para>
/// Every 409 this filter writes carries a <c>reason</c> member (<c>different_request</c>,
/// <c>in_progress</c> or <c>one_time_secret</c>), so a client can tell the three cases apart
/// without parsing prose.
/// </para>
/// </remarks>
internal sealed class IdempotencyFilter : IEndpointFilter
{
    /// <summary>The header this filter reads.</summary>
    internal const string HeaderName = "Idempotency-Key";

    /// <summary>
    /// Value of the <c>reason</c> member when a retry is refused because the first response carried a
    /// one-time secret.
    /// </summary>
    internal const string OneTimeSecretReason = "one_time_secret";

    /// <summary>Value of the <c>reason</c> member when a key is reused for a different request.</summary>
    internal const string DifferentRequestReason = "different_request";

    /// <summary>Value of the <c>reason</c> member when the first request with a key is still running.</summary>
    internal const string InProgressReason = "in_progress";

    /// <summary>The members of an issued credential that are kept so that a retry can name it.</summary>
    private static readonly string[] CredentialReferenceMembers = ["id", "prefix"];

    /// <summary>Longest key accepted. Long enough for a UUID or a hash, short enough to index.</summary>
    private const int MaxKeyLength = 255;

    /// <summary>Status below which a response is worth storing for replay.</summary>
    private const int ServerErrorFloor = 500;

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        HttpContext http = context.HttpContext;

        if (!TryReadKey(http.Request, out string key, out IResult? malformed))
        {
            return malformed ?? await next(context);
        }

        IdempotencyStore store = http.RequestServices.GetRequiredService<IdempotencyStore>();
        string endpoint = DescribeEndpoint(http);
        byte[] requestHash = await ComputeRequestHashAsync(http, endpoint);
        IdempotentReplay replay = ReplayOf(http);

        IdempotencyLookup lookup =
            await store.BeginAsync(key, endpoint, requestHash, http.RequestAborted);

        switch (lookup.Outcome)
        {
            case IdempotencyOutcome.Replay when replay == IdempotentReplay.NeverReplayOneTimeSecret
                                                && IsSuccess(lookup.ResponseStatus):
                return OneTimeSecretNotReplayed(lookup.ResponseBody);

            case IdempotencyOutcome.Replay:
                return new StoredResponseResult(lookup.ResponseStatus, lookup.ResponseBody);

            case IdempotencyOutcome.Conflict:
                return IdempotencyConflict(
                    DifferentRequestReason,
                    "The idempotency key has already been used for a different request.",
                    "This Idempotency-Key was first seen with a different body or on a different "
                    + "route. Reusing one key for two requests is a client mistake, so the stored "
                    + "response is deliberately not replayed. Use a fresh key.");

            case IdempotencyOutcome.InProgress:
                return IdempotencyConflict(
                    InProgressReason,
                    "The first attempt with this idempotency key has not finished.",
                    replay == IdempotentReplay.NeverReplayOneTimeSecret
                        ? "An earlier request carrying this Idempotency-Key is still being handled. "
                          + "Retry shortly. If it succeeds, the retry names the credential it issued, "
                          + "but cannot show its secret again."
                        : "An earlier request carrying this Idempotency-Key is still being handled. "
                          + "Retry shortly; the stored response will be replayed once it completes.");

            case IdempotencyOutcome.Proceed:
            default:
                break;
        }

        return await RunAndStoreAsync(context, next, store, key, endpoint, replay, http);
    }

    /// <summary>
    /// Reduces the response of a credential-issuing request to what a retry needs to name the
    /// credential: its top-level <c>id</c> and <c>prefix</c>, when they are strings or numbers.
    /// </summary>
    /// <param name="body">The response body as written to the client.</param>
    /// <returns>
    /// A JSON object holding only those members, or <see langword="null"/> when the body is empty,
    /// is not a JSON object, or carries neither. It is an allowlist on purpose: whatever else the
    /// response holds, under whatever name, is never stored.
    /// </returns>
    internal static string? CredentialReference(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        JsonNode? root;

        try
        {
            root = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }

        if (root is not JsonObject response)
        {
            return null;
        }

        JsonObject reference = [];

        foreach (string member in CredentialReferenceMembers)
        {
            if (response[member] is JsonValue value
                && value.GetValueKind() is JsonValueKind.String or JsonValueKind.Number)
            {
                reference[member] = value.DeepClone();
            }
        }

        return reference.Count == 0 ? null : reference.ToJsonString();
    }

    /// <summary>Builds a 409 <see cref="ProblemCodes.IdempotencyConflict"/> with a <c>reason</c> member.</summary>
    /// <param name="reason">The machine-readable reason.</param>
    /// <param name="title">Short summary.</param>
    /// <param name="detail">Explanation of this occurrence.</param>
    /// <param name="more">Further extension members, if any.</param>
    /// <returns>The problem result.</returns>
    private static IResult IdempotencyConflict(
        string reason,
        string title,
        string detail,
        Dictionary<string, object?>? more = null)
    {
        Dictionary<string, object?> extensions = more ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        extensions["reason"] = reason;

        return KyberwareProblem.Create(
            StatusCodes.Status409Conflict,
            ProblemCodes.IdempotencyConflict,
            title,
            detail,
            extensions);
    }

    /// <summary>Reads how the current endpoint answers a retry.</summary>
    /// <param name="http">The request.</param>
    /// <returns>The replay mode declared by <see cref="IdempotencyEndpointExtensions.WithIdempotency(RouteHandlerBuilder, IdempotentReplay)"/>.</returns>
    private static IdempotentReplay ReplayOf(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<IdempotencyMetadata>()?.Replay
        ?? IdempotentReplay.StoredResponse;

    /// <summary>Whether a stored status is a success, the only kind of response that can carry a secret.</summary>
    /// <param name="status">The stored status.</param>
    /// <returns><see langword="true"/> for a 2xx status.</returns>
    private static bool IsSuccess(int status) => status is >= 200 and < 300;

    /// <summary>Refuses a retry whose first response carried a one-time secret.</summary>
    /// <param name="storedBody">The stored credential reference (<see cref="CredentialReference"/>).</param>
    /// <returns>A 409 problem naming the credential the first request issued.</returns>
    private static IResult OneTimeSecretNotReplayed(string? storedBody)
    {
        Dictionary<string, object?> extensions = new(StringComparer.Ordinal);

        if (!string.IsNullOrEmpty(storedBody))
        {
            try
            {
                using JsonDocument issued = JsonDocument.Parse(storedBody);

                if (issued.RootElement.ValueKind == JsonValueKind.Object)
                {
                    CopyIdentifier(issued.RootElement, "id", "issued_id", extensions);
                    CopyIdentifier(issued.RootElement, "prefix", "issued_prefix", extensions);
                }
            }
            catch (JsonException)
            {
                // The stored body is written by this filter and is always JSON. If it is not, the
                // refusal is still correct; it only names no credential.
            }
        }

        return IdempotencyConflict(
            OneTimeSecretReason,
            "The credential was already issued; its secret cannot be shown again.",
            "The first request with this Idempotency-Key succeeded and issued the credential named in "
            + "issued_id. Its secret is shown exactly once and is not stored, so this retry cannot "
            + "return it. If the first response was lost, revoke that credential and issue a new one "
            + "with a fresh Idempotency-Key.",
            extensions);
    }

    /// <summary>Copies one identifying member of the stored response into the problem document.</summary>
    /// <param name="issued">The stored response.</param>
    /// <param name="member">Name of the member in the response.</param>
    /// <param name="extension">Name of the member in the problem document.</param>
    /// <param name="extensions">The problem document's extension members.</param>
    private static void CopyIdentifier(
        JsonElement issued,
        string member,
        string extension,
        Dictionary<string, object?> extensions)
    {
        if (!issued.TryGetProperty(member, out JsonElement value))
        {
            return;
        }

        string? text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };

        if (!string.IsNullOrEmpty(text))
        {
            extensions[extension] = text;
        }
    }

    /// <summary>Runs the handler, captures its response and stores it for replay.</summary>
    /// <param name="context">The filter invocation context.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="store">The idempotency store holding the reservation.</param>
    /// <param name="key">The presented key.</param>
    /// <param name="endpoint">The route the key was reserved against.</param>
    /// <param name="replay">How this endpoint answers a retry.</param>
    /// <param name="http">The request.</param>
    /// <returns>A result that has already been written.</returns>
    /// <remarks>
    /// The handler's result is executed here rather than returned, because a result that the
    /// framework executes after the filter chain has already left this method cannot be captured.
    /// Execution writes into a buffer instead of the response stream, so nothing reaches the client
    /// until the same bytes have been stored — a client that receives a response is therefore always
    /// a client whose retry will be answered from the store.
    /// </remarks>
    private static async ValueTask<object?> RunAndStoreAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next,
        IdempotencyStore store,
        string key,
        string endpoint,
        IdempotentReplay replay,
        HttpContext http)
    {
        object? produced;

        try
        {
            produced = await next(context);
        }
        catch (OperationCanceledException)
        {
            await store.AbandonAsync(key, endpoint, CancellationToken.None);
            throw;
        }
        catch (Exception)
        {
            // The reservation is released before the exception is allowed to propagate, so a
            // failure never leaves a key permanently poisoned. The exception itself is not
            // swallowed; the host's exception handler still turns it into a problem document.
            await store.AbandonAsync(key, endpoint, CancellationToken.None);
            throw;
        }

        if (produced is not IResult result)
        {
            // A handler that did not produce a result cannot have its response replayed. The
            // reservation is released so the caller may retry rather than being locked out.
            await store.AbandonAsync(key, endpoint, http.RequestAborted);
            return produced;
        }

        Stream original = http.Response.Body;
        CancellationToken aborted = http.RequestAborted;
        byte[] captured;

        using (MemoryStream buffer = new())
        {
            http.Response.Body = buffer;

            // A caller that has hung up must not cut the response short: its retry is answered with these bytes.
            http.RequestAborted = CancellationToken.None;

            try
            {
                await result.ExecuteAsync(http);
            }
            catch (Exception)
            {
                http.Response.Body = original;
                await store.AbandonAsync(key, endpoint, CancellationToken.None);
                throw;
            }
            finally
            {
                http.RequestAborted = aborted;
            }

            http.Response.Body = original;
            captured = buffer.ToArray();
        }

        int status = http.Response.StatusCode;

        // Detach finalisation from RequestAborted: if the client disconnects after the handler
        // finished, abandoning or completing the reservation must still run so the key does not
        // stay stuck in progress until expiry.
        using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(10));

        if (status < ServerErrorFloor)
        {
            string? stored = captured.Length == 0 ? null : Encoding.UTF8.GetString(captured);

            if (replay == IdempotentReplay.NeverReplayOneTimeSecret && IsSuccess(status))
            {
                stored = CredentialReference(stored);
            }

            await store.CompleteAsync(key, endpoint, status, stored, cleanup.Token);
        }
        else
        {
            await store.AbandonAsync(key, endpoint, cleanup.Token);
        }

        if (captured.Length > 0)
        {
            // The body feature has been restored by now, so this writes through the ordinary
            // response pipeline rather than around it.
            await http.Response.Body.WriteAsync(captured, http.RequestAborted);
        }

        return Results.Empty;
    }

    /// <summary>Reads and validates the header.</summary>
    /// <param name="request">The request.</param>
    /// <param name="key">The key, when one was presented.</param>
    /// <param name="malformed">A problem document when the header is present but unusable.</param>
    /// <returns><see langword="true"/> when a usable key was presented.</returns>
    internal static bool TryReadKey(HttpRequest request, out string key, out IResult? malformed)
    {
        key = string.Empty;
        malformed = null;

        if (!request.Headers.TryGetValue(HeaderName, out Microsoft.Extensions.Primitives.StringValues values))
        {
            return false;
        }

        string candidate = values.ToString().Trim();

        if (candidate.Length is 0 or > MaxKeyLength)
        {
            malformed = KyberwareProblem.Validation(
                HeaderName,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"An idempotency key has 1 to {MaxKeyLength} characters."));

            return false;
        }

        key = candidate;
        return true;
    }

    /// <summary>Names the route a key is reserved against.</summary>
    /// <param name="http">The request.</param>
    /// <returns>The method and the route pattern, for example <c>POST /api/v1/links</c>.</returns>
    /// <remarks>
    /// The route pattern rather than the concrete path, so that <c>PATCH /links/{id}</c> is one
    /// endpoint for reservation purposes while the identifier still enters the hash through the
    /// request line. Two different links patched under one key therefore conflict, which is the
    /// intended answer.
    /// </remarks>
    private static string DescribeEndpoint(HttpContext http)
    {
        string pattern = http.GetEndpoint() is RouteEndpoint routeEndpoint
            ? routeEndpoint.RoutePattern.RawText ?? http.Request.Path.Value ?? "/"
            : http.Request.Path.Value ?? "/";

        return string.Create(CultureInfo.InvariantCulture, $"{http.Request.Method} {pattern}");
    }

    /// <summary>Hashes the request line and the body.</summary>
    /// <param name="http">The request.</param>
    /// <param name="endpoint">The route description.</param>
    /// <returns>A SHA-256 digest of everything that identifies this request.</returns>
    /// <remarks>
    /// The body has already been bound to the handler's parameters by the time a filter runs, so it
    /// is read from the buffered copy the request-buffering middleware left behind. When there is no
    /// seekable body — a request without one — the digest covers the request line alone, which is
    /// exactly right for a <c>DELETE</c>.
    /// </remarks>
    private static async Task<byte[]> ComputeRequestHashAsync(HttpContext http, string endpoint)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        hash.AppendData(Encoding.UTF8.GetBytes(endpoint));
        hash.AppendData(Encoding.UTF8.GetBytes(http.Request.Path.Value ?? string.Empty));
        hash.AppendData(Encoding.UTF8.GetBytes(http.Request.QueryString.Value ?? string.Empty));

        if (http.Request.Body.CanSeek)
        {
            http.Request.Body.Position = 0;

            byte[] rented = new byte[8192];
            int read;

            while ((read = await http.Request.Body.ReadAsync(rented, http.RequestAborted)) > 0)
            {
                hash.AppendData(rented.AsSpan(0, read));
            }

            http.Request.Body.Position = 0;
        }

        return hash.GetHashAndReset();
    }

    /// <summary>Replays a stored response byte for byte.</summary>
    private sealed class StoredResponseResult : IResult
    {
        private readonly int _status;
        private readonly string? _body;

        internal StoredResponseResult(int status, string? body)
        {
            _status = status;
            _body = body;
        }

        /// <inheritdoc />
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);

            httpContext.Response.StatusCode = _status;
            httpContext.Response.Headers["Idempotency-Replayed"] = "true";

            if (string.IsNullOrEmpty(_body))
            {
                return;
            }

            httpContext.Response.ContentType = _status < StatusCodes.Status400BadRequest
                ? "application/json; charset=utf-8"
                : KyberwareProblem.ContentType;
            await httpContext.Response.WriteAsync(_body, Encoding.UTF8, httpContext.RequestAborted);
        }
    }
}

/// <summary>How an idempotent endpoint answers a retry of a request that has already completed.</summary>
internal enum IdempotentReplay
{
    /// <summary>The stored response is replayed byte for byte.</summary>
    StoredResponse,

    /// <summary>
    /// The success response carries a credential secret that is shown exactly once. Only the
    /// credential's id and prefix are stored, and a retry of a successful request is refused with a
    /// 409 that names the issued credential instead of being replayed.
    /// </summary>
    NeverReplayOneTimeSecret,
}

/// <summary>Endpoint metadata that tells <see cref="IdempotencyFilter"/> how to answer a retry.</summary>
/// <param name="Replay">The replay mode.</param>
internal sealed record IdempotencyMetadata(IdempotentReplay Replay);

/// <summary>
/// Attaches <see cref="IdempotencyFilter"/> to an endpoint and documents the header.
/// </summary>
internal static class IdempotencyEndpointExtensions
{
    /// <summary>Makes a write endpoint replayable through <c>Idempotency-Key</c>.</summary>
    /// <param name="builder">The endpoint being built.</param>
    /// <returns>The same builder, for chaining.</returns>
    internal static RouteHandlerBuilder WithIdempotency(this RouteHandlerBuilder builder) =>
        builder.WithIdempotency(IdempotentReplay.StoredResponse);

    /// <summary>Makes a write endpoint idempotent through <c>Idempotency-Key</c>.</summary>
    /// <param name="builder">The endpoint being built.</param>
    /// <param name="replay">
    /// How a retry is answered. An endpoint whose success response carries a one-time secret must pass
    /// <see cref="IdempotentReplay.NeverReplayOneTimeSecret"/>.
    /// </param>
    /// <returns>The same builder, for chaining.</returns>
    internal static RouteHandlerBuilder WithIdempotency(this RouteHandlerBuilder builder, IdempotentReplay replay)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.WithMetadata(new IdempotencyMetadata(replay));
        builder.AddEndpointFilter<IdempotencyFilter>();

        return builder;
    }
}

/// <summary>
/// Leaves the request body readable a second time, so that <see cref="IdempotencyFilter"/> can hash
/// what the handler was given.
/// </summary>
/// <remarks>
/// Minimal APIs bind the body before endpoint filters run, which consumes a non-seekable stream.
/// Buffering has to be switched on before that happens, which means before routing, and it is
/// deliberately limited to the requests that can carry an idempotency key: a write, on an API path,
/// with a body small enough that keeping it in memory is free.
/// </remarks>
internal sealed class IdempotencyBufferingMiddleware
{
    /// <summary>Bodies above this size spill to a temporary file rather than to memory.</summary>
    private const int MemoryThresholdBytes = 64 * 1024;

    /// <summary>Upper bound on buffered request bodies for idempotency hashing.</summary>
    private const int MaxBufferedBodyBytes = 1024 * 1024;

    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next component in the pipeline.</param>
    public IdempotencyBufferingMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>Enables buffering for a request that may carry an idempotency key.</summary>
    /// <param name="context">The request.</param>
    /// <returns>A task that completes when the request has been handled.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (ShouldBuffer(context.Request))
        {
            // The server counts a chunked body too, so that a body without a length gets the same answer. A route
            // with a smaller limit keeps it.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size
                && size.MaxRequestBodySize is null or > MaxBufferedBodyBytes)
            {
                size.MaxRequestBodySize = MaxBufferedBodyBytes;
            }

            if (context.Request.ContentLength is > MaxBufferedBodyBytes)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            context.Request.EnableBuffering(MemoryThresholdBytes, bufferLimit: MaxBufferedBodyBytes);
        }

        await _next(context);
    }

    /// <summary>Whether this request's body has to stay readable.</summary>
    /// <param name="request">The request.</param>
    /// <returns><see langword="true"/> when buffering is needed.</returns>
    /// <remarks>
    /// Both known-length and chunked bodies (<c>Content-Length</c> absent) are buffered up to
    /// <see cref="MaxBufferedBodyBytes"/> so a chunked caller cannot bypass body-hash binding for an
    /// idempotency key. The streamed bulk import is excluded by name.
    /// </remarks>
    private static bool ShouldBuffer(HttpRequest request)
    {
        if (!request.Headers.ContainsKey(IdempotencyFilter.HeaderName))
        {
            return false;
        }

        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            return false;
        }

        if (request.ContentLength == 0)
        {
            return false;
        }

        return !request.Path.StartsWithSegments("/api/v1/links/bulk", StringComparison.OrdinalIgnoreCase);
    }
}
