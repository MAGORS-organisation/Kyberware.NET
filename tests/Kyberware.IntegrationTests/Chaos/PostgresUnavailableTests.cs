using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

using Kyberware.Control.Configuration;
using Kyberware.Edge.Configuration;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Testcontainers.PostgreSql;

namespace Kyberware.IntegrationTests.Chaos;

/// <summary>
/// With PostgreSQL unavailable the edge keeps serving cached links, answers 503 for
/// the ones it has not cached, the control plane answers 503, and nothing anywhere answers 500.
/// </summary>
/// <remarks>
/// <para>
/// The distinction between 503 and 500 is not cosmetic. A 500 tells a load balancer the instance is
/// broken and should be taken out of rotation; a 503 tells it the instance is temporarily unable to
/// answer, which is the truth and is what every client retry policy is written against. A 500 also
/// risks putting the exception — connection strings, host names, stack frames — in front of an
/// unauthenticated caller.
/// </para>
/// <para>
/// This class starts a PostgreSQL of its own and takes it away. It deliberately does not touch the
/// assembly fixture's instance: every other test in the run shares that one, and a container that
/// failed to come back would turn one chaos test into a suite-wide failure.
/// </para>
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The hosts started here are handed to KyberwareIntegrationTest.DisposeWithTest, which "
                    + "disposes them at the end of the test. Disposing one inside the test would stop "
                    + "the very host the next assertion sends a request to.")]
public sealed class PostgresUnavailableTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private PostgreSqlContainer? _postgres;
    private TestDatabase? _chaosDatabase;

    /// <inheritdoc />
    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();

        if (!DockerRequirement.ShouldRun)
        {
            return;
        }

        _postgres = new PostgreSqlBuilder(KyberwareInfrastructureFixture.PostgresImage)
            .WithCleanUp(true)
            .Build();

        await _postgres.StartAsync(Ct);

        string connectionString = _postgres.GetConnectionString();

        await KyberwareInfrastructureFixture.ApplyMigrationAsync(
            new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString,
            cancellationToken: Ct);

        _chaosDatabase = new TestDatabase("postgres", connectionString, connectionString, dropOnDispose: false);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (_chaosDatabase is not null)
        {
            await _chaosDatabase.DisposeAsync();
        }

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    /// <summary>The database inside this class's own container.</summary>
    private TestDatabase Chaos =>
        _chaosDatabase ?? throw new InvalidOperationException("The chaos database was never created.");

    [RequiresDockerFact]
    public async Task PostgresDown_ACachedLinkStillResolves_AndAnUncachedOneIs503NotFoundOr500()
    {
        string host = TestSeed.UniqueHost("chaos-pg");

        Guid tenantId = await TestSeed.TenantAsync(Chaos, "chaos-pg", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Chaos, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(Chaos, tenantId, domainId, "warm", "https://example.test/warm", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Chaos, tenantId, domainId, "cold", "https://example.test/cold", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdgeAgainstChaosPostgres();
        using HttpClient client = edge.CreateDirectClient();

        // Warm one link into both cache levels.
        using (HttpResponseMessage warm = await GetAsync(client, host, "warm"))
        {
            Assert.Equal(HttpStatusCode.Found, warm.StatusCode);
        }

        await _postgres!.StopAsync(Ct);

        try
        {
            using HttpResponseMessage cached = await GetAsync(client, host, "warm");

            Assert.Equal(HttpStatusCode.Found, cached.StatusCode);
            Assert.Equal("https://example.test/warm", cached.Headers.Location?.ToString());

            using HttpResponseMessage uncached = await GetAsync(client, host, "cold");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, uncached.StatusCode);

            string body = await uncached.Content.ReadAsStringAsync(Ct);

            AssertNoInternals(body);

            // The route reads the domain, and no request before the outage did.
            using HttpResponseMessage code = await GetAsync(client, host, "warm/qr");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, code.StatusCode);
            AssertNoInternals(await code.Content.ReadAsStringAsync(Ct));
        }
        finally
        {
            await _postgres.StartAsync(Ct);
        }
    }

    /// <summary>A server that hangs refuses nothing, so only a limit of the edge node ends the wait of a visitor.</summary>
    [RequiresDockerFact]
    public async Task PostgresHangs_AVisitorWaitsForAConnectionOnlyUntilTheTimeLimitOfTheEdgeNode()
    {
        string host = TestSeed.UniqueHost("chaos-hangs");
        Guid tenantId = await TestSeed.TenantAsync(Chaos, "chaos-hangs", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Chaos, tenantId, host, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Chaos, tenantId, domainId, "cold", "https://example.test/cold", cancellationToken: Ct);
        using HttpClient client = StartEdgeAgainstChaosPostgres(
            settings => settings["Kyberware:Persistence:Fast:CommandTimeoutSeconds"] = "1").CreateDirectClient();

        await _postgres!.PauseAsync(Ct);

        try
        {
            long started = Stopwatch.GetTimestamp();
            using HttpResponseMessage uncached = await GetAsync(client, host, "cold");
            TimeSpan waited = Stopwatch.GetElapsedTime(started);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, uncached.StatusCode);
            Assert.InRange(waited, TimeSpan.Zero, TimeSpan.FromSeconds(8));
        }
        finally
        {
            await _postgres.UnpauseAsync(Ct);
        }
    }

    [RequiresDockerFact]
    public async Task PostgresDown_TheControlPlaneAnswers503RatherThan500()
    {
        Guid tenantId = await TestSeed.TenantAsync(Chaos, "chaos-cp", cancellationToken: Ct);

        KyberwareTestHost<KyberwareControlOptions> control = StartControlAgainstChaosPostgres();

        ControlCredentials credentials = await ControlCredentials.IssueApiKeyAsync(
            control,
            Chaos,
            tenantId,
            "owner",
            Ct);

        using HttpClient client = control.CreateDirectClient();

        // One successful call first, so that the failure below is demonstrably the outage and not a
        // misconfiguration.
        using (HttpResponseMessage before = await credentials.GetAsync(client, "/api/v1/links", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        await _postgres!.StopAsync(Ct);

        try
        {
            using HttpResponseMessage during = await credentials.GetAsync(client, "/api/v1/links", Ct);

            string body = await during.Content.ReadAsStringAsync(Ct);

            AssertNoInternals(body);

            Assert.True(
                during.StatusCode == HttpStatusCode.ServiceUnavailable,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The control plane must answer 503 while PostgreSQL is unavailable, "
                    + $"and never a 500. It answered {(int)during.StatusCode}. Body:\n{body}"));
        }
        finally
        {
            await _postgres.StartAsync(Ct);
        }
    }

    [RequiresDockerFact]
    public async Task PostgresDown_AReplicaPublishesTheKeysItKnows_AndOneThatKnowsNoneAnswers503()
    {
        Uri jwks = new("/.well-known/jwks.json", UriKind.Relative);
        MovableClock clock = new(DateTimeOffset.UtcNow);
        using HttpClient warm = StartControlAgainstChaosPostgres(clock).CreateDirectClient();
        using HttpClient cold = StartControlAgainstChaosPostgres(clock).CreateDirectClient();

        string before = await warm.GetStringAsync(jwks, Ct);

        await _postgres!.StopAsync(Ct);

        try
        {
            // Older than the last read of the table, so the replica asks and gets no answer.
            clock.Now = clock.Now.AddMinutes(11);
            Assert.Equal(before, await warm.GetStringAsync(jwks, Ct));

            // A set without the key that signs would be cached by the receivers for as long as they like.
            using HttpResponseMessage unknown = await cold.GetAsync(jwks, Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unknown.StatusCode);
            AssertNoInternals(await unknown.Content.ReadAsStringAsync(Ct));

            // After a day, a key that this replica never read can sign.
            clock.Now = clock.Now.AddDays(1);
            using HttpResponseMessage outOfDate = await warm.GetAsync(jwks, Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, outOfDate.StatusCode);
        }
        finally
        {
            await _postgres.StartAsync(Ct);
        }
    }

    [RequiresDockerFact]
    public async Task PostgresDown_TheEdgeStaysInRotationAndItsReadinessProbeReportsTheDatabaseAsDegraded()
    {
        KyberwareTestHost<EdgeOptions> edge = StartEdgeAgainstChaosPostgres();
        using HttpClient client = edge.CreateDirectClient();

        using (HttpResponseMessage ready = await client.GetAsync(new Uri("http://localhost/readyz"), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            Assert.Contains("database: Healthy", await ready.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        await _postgres!.StopAsync(Ct);

        try
        {
            using HttpResponseMessage degraded = await client.GetAsync(new Uri("http://localhost/readyz"), Ct);
            string body = await degraded.Content.ReadAsStringAsync(Ct);

            // Cached links keep resolving through a PostgreSQL outage, and every
            // edge instance is in the same state, so the probe must not pull the instance out of
            // rotation — that would turn a degraded service into no service. It still has to say
            // what is wrong, in the body an operator and a scraper both read.
            Assert.Equal(HttpStatusCode.OK, degraded.StatusCode);
            Assert.Contains("database: Degraded", body, StringComparison.Ordinal);
            AssertNoInternals(body);
        }
        finally
        {
            await _postgres.StartAsync(Ct);
        }
    }

    /// <summary>Starts the edge against this class's own PostgreSQL and the shared Valkey.</summary>
    private KyberwareTestHost<EdgeOptions> StartEdgeAgainstChaosPostgres(Action<Dictionary<string, string?>>? configure = null)
    {
        Dictionary<string, string?> settings = KyberwareTestSettings.Edge(
            Chaos.ConnectionString,
            Infrastructure.ValkeyConnectionString);
        configure?.Invoke(settings);

        KyberwareTestHost<EdgeOptions> host = new(settings);
        DisposeWithTest(host);

        return host;
    }

    /// <summary>Starts the control plane against this class's own PostgreSQL.</summary>
    private KyberwareTestHost<KyberwareControlOptions> StartControlAgainstChaosPostgres(MovableClock? clock = null)
    {
        Dictionary<string, string?> settings = KyberwareTestSettings.Control(
            Chaos.ConnectionString,
            Infrastructure.ValkeyConnectionString);

        KyberwareTestHost<KyberwareControlOptions> host = new(
            settings,
            clock is null ? null : services => services.AddSingleton<TimeProvider>(clock));
        DisposeWithTest(host);

        return host;
    }

    /// <summary>Issues one resolve request.</summary>
    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string host, string slug)
    {
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}/{slug}")));

        request.Headers.UserAgent.ParseAdd(UserAgents.DesktopChrome);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Fails when a response body leaks anything about how the process is wired.
    /// </summary>
    /// <param name="body">The response body.</param>
    /// <remarks>
    /// No path may answer 500 with internals in the body, and logging the same values is forbidden
    /// too. A failure document says what the caller can do about it and
    /// nothing about the process that produced it.
    /// </remarks>
    private static void AssertNoInternals(string body)
    {
        string[] forbidden =
        [
            "Npgsql",
            "Host=",
            "Password",
            "Username=",
            "   at ",
            "StackTrace",
            "PostgresException",
            "System.",
        ];

        foreach (string fragment in forbidden)
        {
            Assert.DoesNotContain(fragment, body, StringComparison.OrdinalIgnoreCase);
        }
    }
}
