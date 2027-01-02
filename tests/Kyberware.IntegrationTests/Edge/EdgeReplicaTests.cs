using System.Net;

using Kyberware.Edge.Configuration;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using StackExchange.Redis;

namespace Kyberware.IntegrationTests.Edge;

/// <summary>
/// Two edge nodes with one Valkey. They count the visits of a network together, and an address or a network that one of them
/// has banned is banned on the other one too.
/// </summary>
/// <remarks>
/// The counters and the bans stay in the Valkey of the run, so each test has a client network of its own.
/// </remarks>
public sealed class EdgeReplicaTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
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
    public async Task AnAddressThatOneNodeHasBanned_GetsNoLinkFromTheOther()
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
        using HttpResponseMessage banned = await VisitAsync(nodes[1], host, "campaign", "203.0.113.7");
        Assert.Equal(HttpStatusCode.NotFound, banned.StatusCode);

        using HttpResponseMessage other = await VisitAsync(nodes[1], host, "campaign", "203.0.113.9");
        Assert.Equal(HttpStatusCode.Found, other.StatusCode);
    }

    [RequiresDockerFact]
    public async Task ANetworkWithAnEmptyBudget_GetsNoLinkFromAnyNode()
    {
        string host = await SeedAsync();
        HttpClient[] nodes = StartNodesWithABudgetOfOneSlug();

        // The network has five times the budget of an address. The requests go to both nodes, so only Valkey can count them.
        for (int address = 1; address <= 5; address++)
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(nodes[address % 2], host, "guess", $"203.0.120.{address}"));
            Assert.Equal(HttpStatusCode.Found, await StatusAsync(nodes[1], host, "campaign", "203.0.120.200"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(nodes[0], host, "guess", "203.0.120.6"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(nodes[0], host, "campaign", "203.0.120.200"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(nodes[1], host, "campaign", "203.0.120.200"));

        // Each key ends, at the latest with the ban: six budgets of an address, the budget of the network, and its ban.
        await using ConnectionMultiplexer valkey = await ConnectionMultiplexer.ConnectAsync(Infrastructure.ValkeyConnectionString);
        RedisKey[] keys = [.. valkey.GetServer(valkey.GetEndPoints()[0]).Keys(pattern: $"*|{host}}}*")];

        Assert.Equal(8, keys.Length);
        Assert.All(keys, key => Assert.InRange(valkey.GetDatabase().KeyTimeToLive(key) ?? TimeSpan.MaxValue, TimeSpan.Zero, TimeSpan.FromMinutes(15)));
    }

    [RequiresDockerFact]
    public async Task OneAddressWithManyRequestsAtTheSameTime_DoesNotEmptyTheBudgetOfItsNetwork()
    {
        string host = await SeedAsync();
        HttpClient[] nodes = StartNodesWithABudgetOfOneSlug();

        HttpStatusCode[] guesses = await Task.WhenAll(
            Enumerable.Range(0, 60).Select(i => StatusAsync(nodes[i % 2], host, $"guess-{i}", "203.0.121.7")));

        // More than one refusal shows that requests were on their way while the address got its ban.
        Assert.True(guesses.Count(static status => status == HttpStatusCode.TooManyRequests) > 5);
        Assert.Equal(HttpStatusCode.Found, await StatusAsync(nodes[0], host, "campaign", "203.0.121.8"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(nodes[1], host, "guess", "203.0.121.8"));
        Assert.Equal(HttpStatusCode.Found, await StatusAsync(nodes[1], host, "campaign", "203.0.121.9"));
    }

    private HttpClient[] StartNodesWithABudgetOfOneSlug() => [.. Enumerable.Range(0, 2).Select(_ => StartNode(static settings =>
    {
        settings["Kyberware:RateLimits:Edge:NotFound:TokensPerPeriod"] = "1";
        settings["Kyberware:RateLimits:Edge:NotFound:Burst"] = "1";
    }))];

    private static async Task<HttpStatusCode> StatusAsync(HttpClient node, string host, string path, string address)
    {
        using HttpResponseMessage response = await VisitAsync(node, host, path, address);

        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> VisitAsync(HttpClient node, string host, string path, string address)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"http://{host}/{path}"));
        request.Headers.UserAgent.ParseAdd(UserAgents.DesktopChrome);
        request.Headers.Add(AddressOfTheRequest.Header, address);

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
}
