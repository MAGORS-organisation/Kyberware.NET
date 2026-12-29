using System.Globalization;
using System.Text;

using Kyberware.Domain.WellKnown;

using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Kyberware.Edge.WellKnown;

/// <summary>
/// Writes a generated association document to the response with the exact shape Apple and Google
/// accept, and answers a conditional request with 304.
/// </summary>
/// <remarks>
/// <para>
/// The response is assembled by hand rather than through <see cref="Results.Content(string, string?, Encoding?)"/>
/// because the content type has to be the bare string <c>application/json</c>. Passing an encoding to
/// the helper appends <c>; charset=utf-8</c>, and a charset parameter is exactly the kind of detail that
/// makes an association fail with no diagnostic anywhere. Writing
/// <see cref="HttpResponse.ContentType"/> directly is the only way to be certain of the header's bytes.
/// </para>
/// <para>
/// The document is never redirected, never negotiated and never varies on the query string. It varies
/// only on the host, which is part of the authority rather than the representation, so no
/// <c>Vary</c> header is emitted.
/// </para>
/// <para>
/// A document can have 2 MB, and each person can ask for it many times at once. All requests share its bytes, and the server
/// holds only a part of them for each client.
/// </para>
/// </remarks>
internal sealed class WellKnownJsonResult : IResult
{
    /// <summary>
    /// The bytes of one write. The server keeps a copy of a write until the client has read it, and it does not take the next one
    /// while 64 KiB wait.
    /// </summary>
    private const int PartLength = 64 * 1024;

    private readonly ReadOnlyMemory<byte> _payload;
    private readonly string _contentType;
    private readonly string _etag;
    private readonly EntityTagHeaderValue? _parsedETag;
    private readonly string _cacheControl;

    /// <summary>Creates the result.</summary>
    /// <param name="document">The generated document.</param>
    /// <param name="maxAgeSeconds">Value of the <c>max-age</c> directive; matches the server-side cache lifetime.</param>
    internal WellKnownJsonResult(WellKnownDocument document, int maxAgeSeconds)
    {
        ArgumentNullException.ThrowIfNull(document);

        _payload = document.Utf8;
        _contentType = document.ContentType;
        _etag = document.ETag;
        _parsedETag = EntityTagHeaderValue.TryParse(document.ETag, out EntityTagHeaderValue? parsed) ? parsed : null;
        _cacheControl = string.Create(
            CultureInfo.InvariantCulture,
            $"public, max-age={maxAgeSeconds}, stale-while-revalidate={maxAgeSeconds}");
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        HttpResponse response = httpContext.Response;
        IHeaderDictionary headers = response.Headers;

        headers.ETag = _etag;
        headers.CacheControl = _cacheControl;
        headers.XContentTypeOptions = "nosniff";

        if (IsNotModified(httpContext.Request))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        response.StatusCode = StatusCodes.Status200OK;

        // Assigned verbatim. No charset parameter is appended, and none may be.
        response.ContentType = _contentType;
        response.ContentLength = _payload.Length;

        // Kestrel drops the body of a HEAD response on its own, so the same path serves both verbs.
        for (ReadOnlyMemory<byte> rest = _payload; !rest.IsEmpty; rest = rest[Math.Min(rest.Length, PartLength)..])
        {
            await response.Body.WriteAsync(rest[..Math.Min(rest.Length, PartLength)], httpContext.RequestAborted);
        }
    }

    private bool IsNotModified(HttpRequest request)
    {
        StringValues ifNoneMatch = request.Headers.IfNoneMatch;

        if (StringValues.IsNullOrEmpty(ifNoneMatch))
        {
            return false;
        }

        if (!EntityTagHeaderValue.TryParseList(ifNoneMatch, out IList<EntityTagHeaderValue>? candidates))
        {
            // Unparseable validator: serve the full document. Guessing would risk a stale association
            // file living on a device for a week.
            return false;
        }

        foreach (EntityTagHeaderValue candidate in candidates)
        {
            if (candidate.Tag.Equals("*", StringComparison.Ordinal))
            {
                return true;
            }

            // The generated validator is strong, so a weak comparison is the correct one for
            // If-None-Match per RFC 9110 section 13.1.2.
            if (_parsedETag is not null && candidate.Compare(_parsedETag, useStrongComparison: false))
            {
                return true;
            }
        }

        return false;
    }
}
