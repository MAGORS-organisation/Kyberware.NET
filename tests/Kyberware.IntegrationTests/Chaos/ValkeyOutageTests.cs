using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

using DotNet.Testcontainers.Builders;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Edge.Configuration;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using StackExchange.Redis;

using Testcontainers.Redis;

namespace Kyberware.IntegrationTests.Chaos;

/// <summary>
/// While Valkey is stopped or hangs, a visitor gets the same answer as before and does not wait for the shared
/// cache. When Valkey is back, the edge node hears of changes again.
/// </summary>
/// <remarks>
/// <para>
/// The connection string has no time limits, as in a deployment. <see cref="ValkeyUnavailableTests"/> sets short
/// ones to be fast, so it cannot show how long a visitor waits.
/// </para>
/// <para>
/// Each test has a Valkey of its own, because every other test of the run needs the shared one. Its port is fixed:
/// a container that starts again would get a different one, and the edge node would not find it.
/// </para>
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The hosts are handed to KyberwareIntegrationTest.DisposeWithTest, which disposes them "
                    + "at the end of the test.")]
public sealed class ValkeyOutageTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>The waits of the edge node add up to about one second. The rest is for a slow test machine.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private readonly string _host = TestSeed.UniqueHost("valkey-outage");
    private RedisContainer? _valkey;
    private string _connectionString = string.Empty;

    private RedisContainer Valkey => _valkey ?? throw new InvalidOperationException("Valkey was never started.");

    /// <inheritdoc />
    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();

        if (!DockerRequirement.ShouldRun)
        {
            return;
        }

        int port;

        using (TcpListener free = new(IPAddress.Loopback, port: 0))
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }

        _valkey = new RedisBuilder(KyberwareInfrastructureFixture.ValkeyImage)
            .WithPortBinding(port, RedisBuilder.RedisPort)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(RedisBuilder.RedisPort))
            .WithCleanUp(true)
            .Build();
        await _valkey.StartAsync(Ct);
        _connectionString = _valkey.GetConnectionString();

        Guid tenantId = await TestSeed.TenantAsync(Database, "valkey-outage", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, _host, cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "sk.example.app", "TEAM123456", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "known", "https://example.test/old", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "redirect", "https://example.test/", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "page",
            "https://example.test/",
            TestRules.IosAppOrStore("https://apps.apple.com/app/id1234567890", "/promo"),
            cancellationToken: Ct);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        if (_valkey is not null)
        {
            await _valkey.DisposeAsync();
        }
    }

    [RequiresDockerFact]
    public async Task ValkeyStops_NoVisitorWaits_AndTheNodeHearsOfChangesAfterItsRestart()
    {
        using HttpClient visitor = StartNode();
        await WarmUpAsync(visitor);

        await Valkey.StopAsync(Ct);
        await VisitEverythingAsync(visitor);

        await Valkey.StartAsync(Ct);
        await AssertTheNodeHearsOfAChangeAsync(visitor);
    }

    [RequiresDockerFact]
    public async Task ValkeyHangs_NoVisitorWaitsForLongOrGetsAnError_AndTheNodeHearsOfChangesAfterwards()
    {
        using HttpClient visitor = StartNode();
        await WarmUpAsync(visitor);

        // The connections stay open and nothing answers, as with a host that swaps or a network that drops packets.
        await Valkey.PauseAsync(Ct);
        await VisitEverythingAsync(visitor);

        // After some time, the client gives up the connection. The requests that wait for it then must not fail.
        long started = Stopwatch.GetTimestamp();

        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(8))
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => VisitAsync(visitor, "known", HttpStatusCode.Found)));
        }

        await Valkey.UnpauseAsync(Ct);
        await AssertTheNodeHearsOfAChangeAsync(visitor);
    }

    [RequiresDockerFact]
    public async Task AChangeThatTheNodeCannotHearOf_BecauseItIsNotSubscribedAgain_ReachesItsVisitors()
    {
        WarningLog log = new();
        WebApplicationFactory<EdgeOptions> node = StartEdge(valkey: _connectionString)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(
                services => services.AddSingleton<ILoggerProvider>(log)));
        DisposeWithTest(node);
        using HttpClient visitor = node.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await WarmUpAsync(visitor);

        await Valkey.StopAsync(Ct);
        await Valkey.StartAsync(Ct);

        // The client waits at least 2.5 s before it connects again, so this message finds no subscriber.
        await ChangeAsync();

        await Eventually.TrueAsync(
            async () => await IsNewAsync(visitor)
                && log.Lines.Any(line => line.Contains("No subscription", StringComparison.Ordinal)),
            "the new target, although the message about it is lost, and the reason in the log",
            Ct,
            TimeSpan.FromSeconds(15));
    }

    [RequiresDockerFact]
    public async Task ValkeyHangs_NoRequestOfTheManagementApiWaitsForLong()
    {
        KyberwareTestHost<KyberwareControlOptions> replica = StartControl(valkey: _connectionString);
        Guid tenantId = await TestSeed.TenantAsync(Database, "hangs", cancellationToken: Ct);
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(replica, Database, tenantId, KyberwareRoles.Owner, Ct);
        using HttpClient client = replica.CreateDirectClient();
        using (HttpResponseMessage first = await key.GetAsync(client, "/api/v1/tenants/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        await Valkey.PauseAsync(Ct);
        long started = Stopwatch.GetTimestamp();
        TimeSpan longest = TimeSpan.Zero;

        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(12))
        {
            long request = Stopwatch.GetTimestamp();
            using HttpResponseMessage response = await key.GetAsync(client, "/api/v1/tenants/me", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            longest = TimeSpan.FromTicks(Math.Max(longest.Ticks, Stopwatch.GetElapsedTime(request).Ticks));
            await Task.Delay(100, Ct);
        }

        await Valkey.UnpauseAsync(Ct);
        Assert.True(longest < Patience, string.Create(CultureInfo.InvariantCulture, $"A request took {longest.TotalSeconds:0.0} s."));
    }

    [RequiresDockerFact]
    public async Task AKeyThatWasRevokedDuringTheInterruption_StopsWorking_WhenTheControlPlaneListensAgain()
    {
        KyberwareTestHost<KyberwareControlOptions> replica = StartControl(valkey: _connectionString);
        Guid tenantId = await TestSeed.TenantAsync(Database, "revoked", cancellationToken: Ct);
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(replica, Database, tenantId, KyberwareRoles.Owner, Ct);
        using HttpClient client = replica.CreateDirectClient();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync());

        await Valkey.StopAsync(Ct);

        // Another replica revoked the key, and its message found no subscriber.
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE api_keys SET revoked_at = now()", cancellationToken: Ct);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync());

        await Valkey.StartAsync(Ct);

        // The cache keeps a verified key for 60 s.
        await Eventually.TrueAsync(
            async () => await StatusAsync() == HttpStatusCode.Unauthorized,
            "the control plane to refuse the revoked key",
            Ct,
            TimeSpan.FromSeconds(20));

        async Task<HttpStatusCode> StatusAsync()
        {
            using HttpResponseMessage response = await key.GetAsync(client, "/api/v1/tenants/me", Ct);

            return response.StatusCode;
        }
    }

    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANodeThatStartsWithoutValkey_LetsNoVisitorWait_AndHearsOfChangesWhenValkeyComes(bool hangs)
    {
        using (HttpClient other = StartNode())
        {
            await WarmUpAsync(other);
        }

        await (hangs ? Valkey.PauseAsync(Ct) : Valkey.StopAsync(Ct));

        using HttpClient visitor = StartNode();
        await VisitEverythingAsync(visitor);

        await (hangs ? Valkey.UnpauseAsync(Ct) : Valkey.StartAsync(Ct));
        await AssertTheNodeHearsOfAChangeAsync(visitor);
    }

    private HttpClient StartNode() => StartEdge(valkey: _connectionString).CreateDirectClient();

    /// <summary>The first visit of the process. The runtime compiles the code, so its time says nothing about Valkey.</summary>
    private async Task WarmUpAsync(HttpClient visitor)
    {
        using HttpResponseMessage response = await GetAsync(visitor, "known");

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }

    /// <summary>One visit of each kind. No cache has the links, except perhaps the first one.</summary>
    private async Task VisitEverythingAsync(HttpClient visitor)
    {
        await VisitAsync(visitor, "known", HttpStatusCode.Found);
        await VisitAsync(visitor, "redirect", HttpStatusCode.Found);
        await VisitAsync(visitor, "page", HttpStatusCode.OK);
        await VisitAsync(visitor, "nothing-here", HttpStatusCode.NotFound);
        await VisitAsync(visitor, ".well-known/apple-app-site-association", HttpStatusCode.OK);
    }

    private async Task VisitAsync(HttpClient visitor, string path, HttpStatusCode expected)
    {
        long started = Stopwatch.GetTimestamp();
        using HttpResponseMessage response = await GetAsync(visitor, path);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);

        Assert.Equal(expected, response.StatusCode);
        Assert.True(elapsed < Patience, string.Create(CultureInfo.InvariantCulture, $"/{path} took {elapsed.TotalSeconds:0.0} s."));
    }

    /// <summary>
    /// The old target stays in the memory of the node for 30 s, so a new one before that needs the message. The
    /// message is sent again and again, because the node may not be connected yet.
    /// </summary>
    private async Task AssertTheNodeHearsOfAChangeAsync(HttpClient visitor)
    {
        await VisitAsync(visitor, "known", HttpStatusCode.Found);

        await Eventually.TrueAsync(
            async () =>
            {
                await ChangeAsync();

                return await IsNewAsync(visitor);
            },
            "the edge node to hear of the new target",
            Ct,
            TimeSpan.FromSeconds(15));
    }

    /// <summary>Changes the target of the link "known" and tells the edge nodes, as the control plane does.</summary>
    private async Task ChangeAsync()
    {
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE links SET target_url = 'https://example.test/new' WHERE slug = 'known'",
            [],
            Ct);

        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(_connectionString + ",abortConnect=false");
        await using ServiceProvider services = new ServiceCollection().AddHybridCache().Services.BuildServiceProvider();
        LinkCacheInvalidator controlPlane = new(services.GetRequiredService<HybridCache>(), connection);
        await controlPlane.InvalidateLinkAsync(_host, "known", Ct);
    }

    private async Task<bool> IsNewAsync(HttpClient visitor)
    {
        using HttpResponseMessage response = await GetAsync(visitor, "known");

        return response.Headers.Location?.ToString() == "https://example.test/new";
    }

    private async Task<HttpResponseMessage> GetAsync(HttpClient visitor, string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"http://{_host}/{path}"));

        // The link "page" shows the interstitial only on this platform.
        request.Headers.UserAgent.ParseAdd(UserAgents.IosSafari);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));

        return await visitor.SendAsync(request, Ct);
    }
}
