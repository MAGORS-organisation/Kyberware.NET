using System.Collections.Concurrent;

using Kyberware.Control.Identity;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing.Template;

namespace Kyberware.Control.Infrastructure;

/// <summary>Endpoint metadata of a route that a different one replaces.</summary>
/// <param name="Since">The day of the change that deprecated it.</param>
/// <param name="Replacement">What a client uses instead, for example <c>GET /api/v1/analytics/timeseries</c>.</param>
internal sealed record DeprecatedRoute(DateOnly Since, string Replacement)
{
    /// <summary>The value of the header (RFC 9745): the seconds since 1970 after an at sign.</summary>
    internal string HeaderValue => string.Create(
        CultureInfo.InvariantCulture,
        $"@{new DateTimeOffset(Since, TimeOnly.MinValue, TimeSpan.Zero).ToUnixTimeSeconds()}");
}

/// <summary>Marks a route as deprecated.</summary>
internal static class DeprecatedRouteExtensions
{
    /// <summary>
    /// Marks a route as deprecated: in the OpenAPI document, in each of its answers, and in the log. The route works until the
    /// next major version, and section 4 of <c>docs/api-stability.md</c> names it.
    /// </summary>
    /// <typeparam name="TBuilder">The type of the route.</typeparam>
    /// <param name="route">The route.</param>
    /// <param name="since">The day of the change.</param>
    /// <param name="replacement">What a client uses instead, for example <c>GET /api/v1/analytics/timeseries</c>.</param>
    /// <returns>The same route, for chaining.</returns>
    internal static TBuilder Deprecated<TBuilder>(this TBuilder route, DateOnly since, string replacement)
        where TBuilder : IEndpointConventionBuilder =>
        route.WithMetadata(new DeprecatedRoute(since, replacement));
}

/// <summary>Says in each answer of a deprecated route that it is deprecated, and logs one time for each tenant that uses it.</summary>
/// <remarks>It stands directly after the routing, so that an answer of a later part has the headers too, for example a <c>401</c>.</remarks>
/// <param name="next">The next component in the pipeline.</param>
/// <param name="routes">The routes of the control plane.</param>
/// <param name="logger">The logger.</param>
internal sealed partial class DeprecatedRouteMiddleware(RequestDelegate next, EndpointDataSource routes, ILogger<DeprecatedRouteMiddleware> logger)
{
    /// <summary>The header with the day of the change (RFC 9745).</summary>
    internal const string Header = "Deprecation";

    /// <summary>Where a client developer reads what replaces a deprecated route.</summary>
    internal const string Documentation =
        "<https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/api-stability.md>; rel=\"deprecation\"; type=\"text/html\"";

    private readonly ConcurrentDictionary<(string Route, Guid? Tenant), bool> _logged = new();

    /// <summary>Handles a request.</summary>
    /// <param name="context">The request, after routing.</param>
    /// <returns>A task that completes when the request has been handled.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (RouteOf(context) is { } endpoint && endpoint.Metadata.GetMetadata<DeprecatedRoute>() is { } deprecated)
        {
            // Not at once: the exception handler removes the headers of an answer before it writes its own, and the caller is
            // known only after the authentication.
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[Header] = deprecated.HeaderValue;
                context.Response.Headers.Append("Link", Documentation);
                NoteUse(context, endpoint, deprecated);

                return Task.CompletedTask;
            });
        }

        return next(context);
    }

    /// <summary>
    /// The route of a request. When the route does not take the media type of the body, the routing selects an endpoint of the
    /// framework for the <c>415</c> in its place.
    /// </summary>
    private RouteEndpoint? RouteOf(HttpContext context) => context.GetEndpoint() switch
    {
        null => null,
        RouteEndpoint route => route,
        _ => routes.Endpoints.OfType<RouteEndpoint>().FirstOrDefault(route =>
            route.Metadata.GetMetadata<DeprecatedRoute>() is not null
            && route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(context.Request.Method, StringComparer.OrdinalIgnoreCase) == true
            && new TemplateMatcher(new RouteTemplate(route.RoutePattern), []).TryMatch(context.Request.Path, [])),
    };

    private void NoteUse(HttpContext context, RouteEndpoint endpoint, DeprecatedRoute deprecated)
    {
        Guid? tenant = context.User.GetKyberwareCaller()?.TenantId;

        // A request that the route refuses because of its credential does not say that somebody uses the route.
        if (tenant is null && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
        {
            return;
        }

        // The first route of a group has a slash at its end, and docs/api-stability.md and the OpenAPI document have none.
        string route = $"{context.Request.Method} {endpoint.RoutePattern.RawText?.TrimEnd('/')}";

        if (_logged.TryAdd((route, tenant), true))
        {
            LogDeprecatedRoute(logger, route, tenant?.ToString() ?? "none", deprecated.Replacement);
        }
    }

    [LoggerMessage(
        EventId = 5907,
        Level = LogLevel.Warning,
        Message = "The deprecated route {Route} is in use. Tenant: {TenantId}. The route works until the next major version. Use {Replacement}.")]
    private static partial void LogDeprecatedRoute(ILogger logger, string route, string tenantId, string replacement);
}
