using System.Net;

using Kyberware.Edge.Configuration;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Edge;

/// <summary>
/// Two edge nodes with one Valkey. They count the visits of a network together, and a network that one of them has banned
/// is banned on the other one too.
/// </summary>
/// <remarks>
/// The counters and the bans stay in the Valkey of the run, so each test has a client network of its own.
/// </remarks>
public sealed class EdgeReplicaTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string AddressHeader = "X-Test-Client-Address";

    [RequiresDockerTheory]
    [InlineData("campaign", HttpStatusCode.Found)]
    [InlineData("campaign/qr", HttpStatusCode.OK)]
    public async Task TwoNodes_PermitTheConfiguredLimitTogether(string path, HttpStatusCode served)
    {
        string host = await SeedAsync();
        HttpClient[] nodes = [.. Enumerable.Range(0, 2).Select(_ => StartNode(static settings =>
        {
            settings["Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow"] = "10";
            settings["Kyberware:RateLimits:Edge:Qr:PermitsPerWindow"] = "10";
        }))];
        int permitted = 0;

        for (int i = 0; i < 40; i++)
        {
            using HttpResponseMessage response = await VisitAsync(nodes[i % 2], host, path, "198.51.100.7");

            if (response.StatusCode == served)
            {
                permitted++;
                continue;
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.NotNull(response.Headers.RetryAfter);
        }

        Assert.Equal(10, permitted);

        // Another network has a limit of its own.
        using HttpResponseMessage other = await VisitAsync(nodes[0], host, path, "192.0.2.7");
        Assert.Equal(served, other.StatusCode);
    }

    [RequiresDockerFact]
    public async Task ANetworkThatOneNodeHasBanned_GetsNoLinkFromTheOther()
    {
        string host = await SeedAsync();
        HttpClient[] nodes = [.. Enumerable.Range(0, 2).Select(_ => StartNode(static settings =>
        {
            settings["Kyberware:RateLimits:Edge:NotFound:TokensPerPeriod"] = "1";
            settings["Kyberware:RateLimits:Edge:NotFound:Burst"] = "2";
        }))];
        List<HttpStatusCode> guesses = [];

        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage guess = await VisitAsync(nodes[0], host, $"guess-{i}", "203.0.113.7");
            guesses.Add(guess.StatusCode);
        }

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests], guesses);

        // The other node has seen no guess. It learns of the ban with the question that goes along with the limit.
        using HttpResponseMessage banned = await VisitAsync(nodes[1], host, "campaign", "203.0.113.9");
        Assert.Equal(HttpStatusCode.NotFound, banned.StatusCode);

        using HttpResponseMessage other = await VisitAsync(nodes[1], host, "campaign", "192.0.2.7");
        Assert.Equal(HttpStatusCode.Found, other.StatusCode);
    }

    private static async Task<HttpResponseMessage> VisitAsync(HttpClient node, string host, string path, string address)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"http://{host}/{path}"));
        request.Headers.UserAgent.ParseAdd(UserAgents.DesktopChrome);
        request.Headers.Add(AddressHeader, address);

        return await node.SendAsync(request, Ct);
    }

    private async Task<string> SeedAsync()
    {
        string host = TestSeed.UniqueHost("edge-replicas");
        Guid tenantId = await TestSeed.TenantAsync(Database, "edge-replicas", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "campaign", "https://example.test/", cancellationToken: Ct);

        return host;
    }

    private HttpClient StartNode(Action<Dictionary<string, string?>> configure)
    {
        WebApplicationFactory<EdgeOptions> node = StartEdge(configure).WithWebHostBuilder(static builder =>
            builder.ConfigureTestServices(static services => services.AddSingleton<IStartupFilter, AddressOfTheRequest>()));
        DisposeWithTest(node);

        return node.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    /// <summary>The test server gives a request no client address, so the request names one.</summary>
    private sealed class AddressOfTheRequest : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            _ = app.Use(static (context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers[AddressHeader].ToString());

                return following(context);
            });
            next(app);
        };
    }
}
