using System.Net;

using Kyberware.ContractTests.Released;
using Kyberware.Control.Configuration;
using Kyberware.Control.Infrastructure;
using Kyberware.Control.Infrastructure.OpenApi;
using Kyberware.Edge.Configuration;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>What <c>docs/api-stability.md</c> promises about a deprecated interface. No interface is deprecated now, so the tests make a route.</summary>
[Collection(ControlApiTests.Name)]
public sealed class DeprecatedRouteTests(OpenApiDocumentFixture api)
{
    [Theory]
    [InlineData("/old", HttpStatusCode.OK)]
    [InlineData("/old-fails", HttpStatusCode.InternalServerError)]
    [InlineData("/old-guarded", HttpStatusCode.Unauthorized)]
    public async Task EachAnswer_HasTheHeaderOfRfc9745(string path, HttpStatusCode status)
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = app.GetTestClient();

        using HttpResponseMessage answer = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);

        Assert.Equal(status, answer.StatusCode);
        Assert.Equal("@1801440000", Assert.Single(answer.Headers.GetValues("Deprecation")));
        Assert.Contains("/docs/api-stability.md>; rel=\"deprecation\"", Assert.Single(answer.Headers.GetValues("Link")), StringComparison.Ordinal);
    }

    /// <summary>For a body that the route does not take, the routing selects an endpoint of the framework, and not the route.</summary>
    [Theory]
    [InlineData("/old-body/1", "POST", HttpStatusCode.UnsupportedMediaType, true)]
    [InlineData("/old-body/1", "PUT", HttpStatusCode.MethodNotAllowed, false)]
    [InlineData("/new-body/1", "POST", HttpStatusCode.UnsupportedMediaType, false)]
    public async Task ARefusedBody_HasTheHeaderOfItsRoute(string path, string method, HttpStatusCode status, bool isDeprecated)
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = app.GetTestClient();
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative)) { Content = new StringContent("text") };

        using HttpResponseMessage answer = await client.SendAsync(request, Ct);

        Assert.Equal(status, answer.StatusCode);
        Assert.Equal(isDeprecated, answer.Headers.Contains("Deprecation"));
        Assert.Equal(isDeprecated, answer.Headers.Contains("Link"));
    }

    [Fact]
    public async Task ACurrentRoute_HasNoSuchHeader()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = app.GetTestClient();

        using HttpResponseMessage answer = await client.GetAsync(new Uri("/new", UriKind.Relative), Ct);

        Assert.False(answer.Headers.Contains("Deprecation"));
        Assert.False(answer.Headers.Contains("Link"));
    }

    [Fact]
    public async Task TheLog_NamesARouteInUseOneTime_AndNotARequestWithoutACredential()
    {
        using LogLines log = new();
        await using WebApplication app = await StartAsync(log);
        using HttpClient client = app.GetTestClient();

        foreach (string path in (string[])["/old", "/old", "/old-guarded", "/new"])
        {
            using HttpResponseMessage answer = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        }

        Assert.Equal(
            ["Warning 5907 The deprecated route GET /old is in use. Tenant: none. The route works until the next major version. Use GET /new."],
            log.Lines);
    }

    [Fact]
    public async Task TheDocument_SaysSinceWhen_AndWhatToUse()
    {
        await using WebApplication app = await StartAsync();
        using HttpClient client = app.GetTestClient();

        JsonNode document = JsonNode.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct))!;

        Assert.True((bool?)document["paths"]!["/old"]!["get"]!["deprecated"]);
        Assert.StartsWith(
            "Deprecated since 2027-02-01. Use `GET /new`.", (string?)document["paths"]!["/old"]!["get"]!["description"], StringComparison.Ordinal);
        Assert.Null(document["paths"]!["/new"]!["get"]!["deprecated"]);
        Assert.Equal(["GET /old"], Unnamed(document.AsObject(), "| `GET /old-fails` | `GET /new` |"));
    }

    [Fact]
    public void EachDeprecatedInterface_IsNamedInTheStabilityDocument()
    {
        string stability = RepositoryLayout.Read("docs/api-stability.md");
        string section = stability[stability.IndexOf("\n## 4. ", StringComparison.Ordinal)..stability.IndexOf("\n## 5. ", StringComparison.Ordinal)];

        IEnumerable<string> settings =
        [
            .. RenamedControlSettings.All.Concat(RenamedEdgeSettings.All).Where(setting => setting.StillWorks).Select(setting => setting.Old),

            // A value of the chart with `deprecated` in values.schema.json.
            .. from setting in SettingsInterface.Build([])["properties"]!.AsObject()
               where (bool?)setting.Value!["deprecated"] == true
               select setting.Key[(setting.Key.LastIndexOf(' ') + 1)..],
        ];
        string[] missing = [.. Unnamed(api.Document, section), .. settings.Where(setting => !section.Contains($"`{setting}`", StringComparison.Ordinal)).Distinct()];

        Assert.True(
            missing.Length == 0,
            $"Section 4 of docs/api-stability.md must name each deprecated interface in backticks, with its replacement. It does not name {string.Join(", ", missing)}.");
    }

    /// <summary>The deprecated routes that a text does not name.</summary>
    private static IEnumerable<string> Unnamed(JsonObject document, string text) =>
        from operation in OpenApiComparison.Operations(document)
        where (bool?)operation.Value["deprecated"] == true && !text.Contains($"`{operation.Key}`", StringComparison.Ordinal)
        select operation.Key;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<WebApplication> StartAsync(LogLines? log = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails().AddAuthorization();
        builder.Services.AddAuthentication("none").AddBearerToken("none");

        // Not a call: the generator for the XML comments replaces each call, and this project does not have it.
        Func<IServiceCollection, Action<OpenApiOptions>, IServiceCollection> addOpenApi = OpenApiServiceCollectionExtensions.AddOpenApi;
        _ = addOpenApi(builder.Services, options => options.AddOperationTransformer<OperationContractTransformer>());

        builder.Logging.ClearProviders();

        if (log is not null)
        {
            builder.Logging.AddProvider(log);
        }

        WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.UseRouting();
        app.UseMiddleware<DeprecatedRouteMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();

        DateOnly since = new(2027, 2, 1);
        app.MapGet("/new", () => "new").AllowAnonymous();
        app.MapGet("/old", () => "old").AllowAnonymous().Deprecated(since, "GET /new");
        app.MapGet("/old-fails", string () => throw new InvalidOperationException()).AllowAnonymous().Deprecated(since, "GET /new");
        app.MapGet("/old-guarded", () => "old").RequireAuthorization().Deprecated(since, "GET /new").ExcludeFromDescription();
        app.MapPost("/old-body/{id}", (string id, JsonNode body) => id).AllowAnonymous().Deprecated(since, "GET /new").ExcludeFromDescription();
        app.MapPost("/new-body/{id}", (string id, JsonNode body) => id).AllowAnonymous().ExcludeFromDescription();
        app.MapOpenApi();
        await app.StartAsync(Ct);

        return app;
    }

    /// <summary>Keeps the lines that the middleware writes to the log.</summary>
    private sealed class LogLines : ILoggerProvider, ILogger
    {
        internal List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(nameof(DeprecatedRouteMiddleware), StringComparison.Ordinal) ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add($"{logLevel} {eventId.Id} {formatter(state, exception)}");

        public void Dispose()
        {
        }
    }
}
