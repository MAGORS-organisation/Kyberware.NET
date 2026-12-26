using System.Text.Json;

using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// A request that no route can handle gets its answer before the authorization, so that a wrong path does not look like
/// a wrong key. Everything else goes on to the authorization.
/// </summary>
public sealed class RouteRefusalMiddlewareTests
{
    private bool _passedOn;

    [Fact]
    public async Task APathWithoutARoute_Is404()
    {
        DefaultHttpContext http = await InvokeAsync("/api/v1/nothing", endpoint: null);

        JsonElement document = ControlCore.AnswerOf(http);
        Assert.False(_passedOn);
        Assert.Equal(404, http.Response.StatusCode);
        Assert.Equal(ProblemCodes.NotFound, document.GetProperty("type").GetString());

        // A client can tell a path that does not exist from a resource that does not exist.
        Assert.Equal("unknown_path", document.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ARouteThatSomebodyForgotToGuard_GoesOnToTheAuthorization()
    {
        // The fallback policy refuses such a route. The answer here would be an open route.
        RouteEndpoint route = new(
            http => http.Response.WriteAsync("served"),
            RoutePatternFactory.Parse("/api/v1/forgotten"),
            order: 0,
            EndpointMetadataCollection.Empty,
            displayName: null);

        DefaultHttpContext http = await InvokeAsync("/api/v1/forgotten", route);

        Assert.True(_passedOn);
        Assert.Equal(0, http.Response.Body.Length);
    }

    [Fact]
    public async Task AWrongMethodOrMediaType_GetsTheAnswerOfTheFramework()
    {
        // The routing selects an endpoint that is not a route. It sets the status and the Allow header.
        Endpoint refusal = new(
            http =>
            {
                http.Response.StatusCode = 405;
                http.Response.Headers.Allow = "GET, POST";
                return Task.CompletedTask;
            },
            EndpointMetadataCollection.Empty,
            displayName: null);

        DefaultHttpContext http = await InvokeAsync("/api/v1/links", refusal);

        Assert.False(_passedOn);
        Assert.Equal(405, http.Response.StatusCode);
        Assert.Equal("GET, POST", http.Response.Headers.Allow);
    }

    [Theory]
    [InlineData("kyberware-cli/1.0.0-a1", "/api/v1/links", true)]
    [InlineData("kyberware-cli/1.0.0-a3", "/api/v1/links", true)]
    [InlineData("kyberware-cli/1.0.0-a3-dev", "/API/V1/links", true)]
    [InlineData("kyberware-cli/1.0.0-a3", "/api/v1/nothing", true)]
    [InlineData("kyberware-cli/1.0.0-a3", "/healthz", false)]
    [InlineData("kyberware-cli/1.0.0-a3", "/api/v10/links", false)]
    [InlineData("kyberware-cli/1.0.0-b1", "/api/v1/links", false)]
    [InlineData("kyberware-cli/1.0.0", "/api/v1/links", false)]
    [InlineData("kyberware-cli/1.1.0-a1", "/api/v1/links", false)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) Firefox/140.0", "/api/v1/links", false)]
    [InlineData("", "/api/v1/links", false)]
    public async Task ACliClientFromBeforeTheStableApi_IsRefused(string userAgent, string path, bool isRefused)
    {
        // Such a client takes the first page of a list for the full list.
        DefaultHttpContext http = await InvokeAsync(path, endpoint: null, userAgent);

        JsonElement document = ControlCore.AnswerOf(http);
        Assert.Equal(isRefused ? 400 : 404, http.Response.StatusCode);
        Assert.Equal(isRefused ? ProblemCodes.ClientTooOld : ProblemCodes.NotFound, document.GetProperty("type").GetString());
    }

    [Fact]
    public void TheRefusalOfTheOldCliClients_EndsWithTheFirstReleaseAfter1_0_0()
    {
        Version? release = typeof(RouteRefusalMiddleware).Assembly.GetName().Version;

        Assert.True(
            release < new Version(1, 0, 1),
            "Remove the check of the User-Agent from RouteRefusalMiddleware, and its two tests: only the pre-releases of 1.0.0 needed it.");
    }

    private async Task<DefaultHttpContext> InvokeAsync(string path, Endpoint? endpoint, string userAgent = "")
    {
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Get, path);
        http.Request.Headers.UserAgent = userAgent;
        http.SetEndpoint(endpoint);

        await new RouteRefusalMiddleware(_ =>
        {
            _passedOn = true;
            return Task.CompletedTask;
        }).InvokeAsync(http);

        return http;
    }
}
