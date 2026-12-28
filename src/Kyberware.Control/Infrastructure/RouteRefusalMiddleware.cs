namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Answers a request that no route can handle, before the authorization turns it into a wrong key: <c>404</c>,
/// <c>405</c> or <c>415</c>, and <c>400</c> for a CLI client that is too old for this API.
/// </summary>
/// <remarks>
/// The authorization refuses each request that has no policy, and that stays the protection of a route that somebody
/// forgot to guard: such a route is a <see cref="RouteEndpoint"/>, and this middleware passes it on.
/// </remarks>
internal sealed class RouteRefusalMiddleware
{
    /// <summary>
    /// The start of the User-Agent of the CLI clients from before the API was stable. They read only the first page of
    /// a list and take it for the full list. Remove this check with the first release after <c>1.0.0</c>.
    /// </summary>
    private const string OldCli = "kyberware-cli/1.0.0-a";

    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next component in the pipeline.</param>
    public RouteRefusalMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>Refuses the request, or passes it on.</summary>
    /// <param name="context">The request, after routing.</param>
    /// <returns>A task that completes when the request has been handled.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (ManagementApi.Owns(context.Request)
            && context.Request.Headers.UserAgent.ToString().StartsWith(OldCli, StringComparison.Ordinal))
        {
            return KyberwareProblem.Create(
                StatusCodes.Status400BadRequest,
                ProblemCodes.ClientTooOld,
                "This CLI client is too old for this server.",
                "Install the CLI client 1.0.0-b1 or later: https://github.com/MAGORS-organisation/Kyberware.NET/releases")
                .ExecuteAsync(context);
        }

        switch (context.GetEndpoint())
        {
            case RouteEndpoint:
                return _next(context);

            // The endpoint that the framework selects for 405 and 415. It sets the status and the Allow header.
            case { RequestDelegate: { } refuse }:
                return refuse(context);

            default:
                return KyberwareProblem.Create(
                    StatusCodes.Status404NotFound,
                    ProblemCodes.NotFound,
                    "This server has no such path.",
                    "Look at the path, and at the form of each identifier in it.",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { [ProblemMembers.Reason] = ProblemReasons.UnknownPath })
                    .ExecuteAsync(context);
        }
    }
}
