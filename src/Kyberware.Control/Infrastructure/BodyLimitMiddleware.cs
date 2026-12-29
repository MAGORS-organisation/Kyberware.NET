using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;

namespace Kyberware.Control.Infrastructure;

/// <summary>Limits the body of each request to the management API, also of a route that somebody adds later.</summary>
/// <remarks>
/// <para>
/// The limit of the server is 30,000,000 bytes, and the control plane holds a body several times while it reads and stores it.
/// All tenants share this memory. No stored value needs a body of this size.
/// </para>
/// <para>
/// A route with a limit of its own has it in its metadata (<c>RequestSizeLimitAttribute</c>), and the routing has set it already.
/// The server also counts a body without a length. The reader of the body turns its refusal into <c>413</c>.
/// </para>
/// </remarks>
internal sealed class BodyLimitMiddleware
{
    /// <summary>The most bytes of a body, for a route without a limit of its own.</summary>
    internal const int MaxBytes = 1024 * 1024;

    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next component in the pipeline.</param>
    public BodyLimitMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>Sets the limit, and passes the request on.</summary>
    /// <param name="context">The request, after routing.</param>
    /// <returns>A task that completes when the request has been handled.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (ManagementApi.Owns(context.Request)
            && context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is null
            && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size
            && size.MaxRequestBodySize is null or > MaxBytes)
        {
            size.MaxRequestBodySize = MaxBytes;
        }

        return _next(context);
    }
}
