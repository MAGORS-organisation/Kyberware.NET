using System.ComponentModel.DataAnnotations;
using System.Text.Json;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;
using Kyberware.Persistence.Repositories;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The query string of a management request: what a route refuses, and what it says about it. The rules come from the
/// attributes of a real handler, which the framework reads for a host that never starts.
/// </summary>
public sealed class QueryRulesTests : IAsyncDisposable
{
    /// <summary>A cursor of the short links, with the keys that the list writes.</summary>
    private const string CursorOfTheLinks = "WyJsaW5rcyIsIjIwMjYtMTItMjZUMTI6MDA6MDAuMDAwMDAwMCswMDowMCIsIjEzMDEzNDIxOTA1OTIzNjg2NCJd";

    private readonly WebApplication _app = WebApplication.CreateSlimBuilder().Build();

    public QueryRulesTests()
    {
        _app.MapGet(
                "/api/v1/things",
                static (
                    [FromQuery(Name = "search")] string? search,
                    [FromQuery(Name = "domain_id")] Guid? domainId,
                    [FromQuery(Name = "is_active")] bool? isActive,
                    [FromQuery(Name = "from")] DateTimeOffset? from,
                    [FromQuery(Name = "interval_seconds"), Range(2, 60)] int? interval,
                    [FromQuery(Name = "size")] int? size,
                    [AsParameters] PageQuery page) => TypedResults.Ok())
            .WithPaging(LinkRepository.Order);
        _app.MapGet("/api/v1/nothing", static () => TypedResults.Ok());
        _app.MapGet("/api/v1/time", static ([FromQuery(Name = "at")] DateTimeOffset at) => TypedResults.Ok(at.ToString("O")));
        _app.MapGet("/v1/things", static ([FromQuery(Name = "search")] string? search) => TypedResults.Ok());
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    [Fact]
    public void TheNames_AreTheNamesOfTheAttributes() =>
        Assert.Equal(
            ["search", "domain_id", "is_active", "from", "interval_seconds", "size", "limit", "cursor"],
            new QueryRules(Route("/api/v1/things")).Names);

    [Theory]
    [InlineData("?search=a&domain_id=0198c6f0-0000-7000-8000-000000000001&is_active=true&limit=200")]
    [InlineData("?search=")]
    [InlineData("?is_active=True")] // The text of Python and .NET.
    [InlineData("?is_active=FALSE")]
    [InlineData("?from=2026-12-24T18:00:00Z")]
    [InlineData("?from=2026-12-24T18:00:00.5%2B01:00")]
    [InlineData("?from=2026-12-24T18:00:00.123456789Z")]
    [InlineData("?from=2026-12-24T18:00Z")]
    [InlineData("?from=2026-12-24T18:00:00")]
    [InlineData("?limit=1&interval_seconds=60&size=-5")]
    [InlineData("?cursor=" + CursorOfTheLinks)]
    public void AValidQuery_HasNoErrors(string query) => Assert.Empty(Check(query));

    [Theory]
    [InlineData("?domainId=a", "domainId", "This route has no such parameter. Its name is domain_id.")]
    [InlineData("?Limit=5", "Limit", "This route has no such parameter. Its name is limit.")]
    [InlineData("?sort=a", "sort", "This route has no such parameter. It has: search, domain_id, is_active, from, interval_seconds, size, limit, cursor.")]
    [InlineData("?search=a&search=b", "search", "Send this parameter only once.")]
    [InlineData("?limit=5&LIMIT=6", "limit", "Send this parameter only once.")]
    [InlineData("?limit=five", "limit", "The value must be a whole number.")]
    [InlineData("?limit=", "limit", "The value must be a whole number.")]
    [InlineData("?limit=5.0", "limit", "The value must be a whole number.")]
    [InlineData("?limit=0", "limit", "The value must be from 1 to 200.")]
    [InlineData("?limit=201", "limit", "The value must be from 1 to 200.")]
    [InlineData("?limit=99999999999", "limit", "The value must be from 1 to 200.")]
    [InlineData("?limit=-99999999999", "limit", "The value must be from 1 to 200.")]
    [InlineData("?size=99999999999", "size", "The value must be from -2147483648 to 2147483647.")]
    [InlineData("?interval_seconds=1", "interval_seconds", "The value must be from 2 to 60.")]
    [InlineData("?is_active=1", "is_active", "The value must be true or false.")]
    [InlineData("?is_active=", "is_active", "The value must be true or false.")]
    [InlineData("?domain_id=x", "domain_id", "The value must be a UUID.")]
    [InlineData("?domain_id=", "domain_id", "The value must be a UUID.")]
    [InlineData("?from=2026-12-24T18:00:00+01:00", "from", Rfc3339.Expected + " In a query string, + is %2B.")]
    [InlineData("?from=2026-12-24", "from", Rfc3339.Expected + " In a query string, + is %2B.")]
    [InlineData("?from=9999-12-31T23:59:59.999999999Z", "from", "The year must be before 9999.")]
    [InlineData("?cursor=", "cursor", "The value is not a cursor of this list. Without this parameter, the list starts with the first page.")]
    [InlineData("?cursor=abc", "cursor", "The value is not a cursor of this list. Without this parameter, the list starts with the first page.")]
    [InlineData("?search=a%00b", "search", "The value has the character U+0000, which is not permitted.")]
    public void AnInvalidQuery_NamesTheParameter(string query, string name, string sentence)
    {
        KeyValuePair<string, string[]> error = Assert.Single(Check(query));

        Assert.Equal(name, error.Key);
        Assert.Equal([sentence], error.Value);
    }

    [Theory]
    [InlineData("?at=2026-12-24T18:00:00", "2026-12-24T18:00:00.0000000+00:00")]
    [InlineData("?at=2026-07-24T18:00", "2026-07-24T18:00:00.0000000+00:00")]
    [InlineData("?at=2026-12-24T18:00:00%2B01:00", "2026-12-24T18:00:00.0000000+01:00")]
    public async Task ATimeWithoutAnOffset_IsUtc_AlsoForTheHandler(string query, string expected)
    {
        // The check reads the value, and then the framework reads it again for the handler.
        (DefaultHttpContext http, bool passedOn) = await InvokeAsync("/api/v1/time", query);
        Assert.True(passedOn);

        await Route("/api/v1/time").RequestDelegate!(http);

        Assert.Equal(expected, ControlCore.AnswerOf(http).GetString());
    }

    [Fact]
    public void ARouteWithoutParameters_SaysThatItHasNone() =>
        Assert.Equal(
            ["This route has no query parameters."],
            Check("?limit=5", "/api/v1/nothing")["limit"]);

    [Fact]
    public async Task AllErrors_AreInOneAnswer_BeforeTheHandler()
    {
        (DefaultHttpContext http, bool passedOn) = await InvokeAsync("/api/v1/things", "?domainId=a&limit=0&is_active=1&search=a");

        JsonElement document = ControlCore.AnswerOf(http);
        Assert.False(passedOn);
        Assert.Equal(400, http.Response.StatusCode);
        Assert.Equal(ProblemCodes.ValidationFailed, document.GetProperty("type").GetString());
        Assert.Equal(
            ["domainId", "limit", "is_active"],
            document.GetProperty("errors").EnumerateObject().Select(error => error.Name));
        Assert.False(document.TryGetProperty("detail", out _));
    }

    [Fact]
    public async Task OneError_IsAlsoTheDetail()
    {
        // A person reads the detail first. It is the same for an error that a handler finds.
        (DefaultHttpContext http, _) = await InvokeAsync("/api/v1/things", "?limit=0");

        Assert.Equal("The value must be from 1 to 200.", ControlCore.AnswerOf(http).GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("/api/v1/things", "")]
    [InlineData("/api/v1/things", "?search=a")]
    [InlineData("/v1/things", "?anything=a")] // The SDK routes and the rest stay open.
    public async Task EveryOtherRequest_GoesOnToTheHandler(string path, string query) =>
        Assert.True((await InvokeAsync(path, query)).PassedOn);

    private Dictionary<string, string[]> Check(string query, string path = "/api/v1/things") =>
        new QueryRules(Route(path)).Check(new QueryCollection(QueryHelpers.ParseQuery(query)));

    private async Task<(DefaultHttpContext Http, bool PassedOn)> InvokeAsync(string path, string query)
    {
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Get, path);
        http.Request.QueryString = new QueryString(query);
        http.SetEndpoint(Route(path));
        bool passedOn = false;

        await new QueryCheckMiddleware(_ =>
        {
            passedOn = true;
            return Task.CompletedTask;
        }).InvokeAsync(http);

        return (http, passedOn);
    }

    private RouteEndpoint Route(string path) =>
        ((IEndpointRouteBuilder)_app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(route => route.RoutePattern.RawText == path);
}
