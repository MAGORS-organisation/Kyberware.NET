using Kyberware.Control.Features.Shared;
using Kyberware.Control.Workers;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kyberware.SecurityTests.Ssrf;

/// <summary>
/// The operator names the source of the GeoIP database, but the source decides where its redirect points.
/// The client that follows it must not reach the network of the deployment, unless the operator says so.
/// </summary>
/// <remarks>
/// The client under test is the one that <c>AddKyberwareWorkers</c> registers, against a listener on loopback.
/// </remarks>
public sealed class GeoIpSourceGuardTests : IAsyncLifetime
{
    /// <summary>The start of a gzip stream. Its content does not matter, because nobody unpacks it.</summary>
    private static readonly byte[] Packed = [0x1F, 0x8B, 0x08, 0x00, 0x01, 0x02, 0x03, 0x04];

    private WebApplication? _internalServer;
    private int _requests;

    public async ValueTask InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        _internalServer = builder.Build();
        _internalServer.MapGet("/{**path}", () =>
        {
            Interlocked.Increment(ref _requests);
            return Results.Text("internal");
        });
        _internalServer.MapGet("/packed", static (HttpResponse response) =>
        {
            response.Headers.ContentEncoding = "gzip";
            return Results.Bytes(Packed);
        });

        await _internalServer.StartAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_internalServer is not null)
        {
            await _internalServer.DisposeAsync();
        }
    }

    [Fact]
    public async Task ByDefault_TheClientRefusesAnInternalServer()
    {
        await using ServiceProvider provider = Build(allowPrivateSource: false);

        foreach (string url in (string[])[_internalServer!.Urls.First(), "http://169.254.169.254/latest/meta-data/", "http://localhost/"])
        {
            HttpRequestException refusal =
                await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(provider, url));

            Assert.IsType<DisallowedEndpointException>(refusal.GetBaseException());
        }

        Assert.Equal(0, _requests);
    }

    [Fact]
    public async Task WithAllowPrivateSource_AMirrorInTheOwnNetworkWorks()
    {
        await using ServiceProvider provider = Build(allowPrivateSource: true);

        Assert.Equal("internal", await GetAsync(provider, _internalServer!.Urls.First()));
        Assert.Equal(1, _requests);
    }

    [Fact]
    public async Task TheClient_NeverFollowsARedirectOnItsOwn()
    {
        await using WebApplication redirecting = await StartRedirectAsync(_internalServer!.Urls.First());
        await using ServiceProvider provider = Build(allowPrivateSource: true);
        using HttpClient client = Client(provider);

        using HttpResponseMessage response =
            await client.GetAsync(redirecting.Urls.First(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(0, _requests);
    }

    [Fact]
    public async Task TheClient_TakesTheFileAsTheServerHasIt()
    {
        // Some servers mark a .gz file as an encoded answer. Without the packing, the SHA-256 of the file is never the
        // one in the checksum file, and the size limit would not count what the network brings.
        await using ServiceProvider provider = Build(allowPrivateSource: true);
        using HttpClient client = Client(provider);

        byte[] answer = await client.GetByteArrayAsync(
            _internalServer!.Urls.First() + "/packed", TestContext.Current.CancellationToken);

        Assert.Equal(Packed, answer);
    }

    [Fact]
    public async Task TheLicenceKeyAndASignedUrl_AreNotLogged()
    {
        // The provider redirects to a URL whose query is a credential, and the client factory logs each request.
        using CapturingLoggerProvider logs = new();
        await using ServiceProvider provider = Build(allowPrivateSource: true, logs);
        using HttpClient client = Client(provider);
        using HttpRequestMessage request = new(HttpMethod.Get, _internalServer!.Urls.First() + "/db.tar.gz?signature=signed-secret");
        request.Headers.Authorization = new("Basic", "licence-secret");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(1, _requests);
        Assert.Contains(logs.Entries, static entry => entry.Everything.Contains("db.tar.gz", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, static entry => entry.Everything.Contains("secret", StringComparison.Ordinal));
    }

    private static async Task<WebApplication> StartRedirectAsync(string target)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        WebApplication server = builder.Build();
        server.MapGet("/", () => Results.Redirect(target));
        await server.StartAsync(TestContext.Current.CancellationToken);

        return server;
    }

    private static async Task<string> GetAsync(ServiceProvider provider, string url)
    {
        using HttpClient client = Client(provider);
        return await client.GetStringAsync(url, TestContext.Current.CancellationToken);
    }

    private static HttpClient Client(ServiceProvider provider) =>
        provider.GetRequiredService<IHttpClientFactory>().CreateClient(GeoIpDatabaseUpdater.HttpClientName);

    private static ServiceProvider Build(bool allowPrivateSource, ILoggerProvider? logs = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none",
                ["Kyberware:Workers:GeoIpUpdate:AllowPrivateSource"] = allowPrivateSource ? "true" : "false",
            })
            .Build();

        ServiceCollection services = new();
        services.AddLogging(logging =>
        {
            if (logs is not null)
            {
                logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs);
            }
        });
        services.AddKyberwareWorkers(configuration);

        return services.BuildServiceProvider();
    }
}
