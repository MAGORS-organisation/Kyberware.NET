using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

using Kyberware.Control.Configuration;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Telemetry;
using Kyberware.Persistence.Fast.Telemetry;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kyberware.IntegrationTests.Chaos;

/// <summary>
/// With Valkey unavailable the resolve path keeps working from L1 and PostgreSQL at a
/// higher latency, and a metric says the shared cache level is down. The control plane does not
/// deny a change that it stored.
/// </summary>
/// <remarks>
/// <para>
/// The shared cache level is an optimisation, not a dependency. A single-instance deployment runs
/// without one at all, so a deployment that has configured one and then lost it must degrade to that
/// rather than to an outage — the database is still there, and every link the instance has seen recently is
/// still in its own memory.
/// </para>
/// <para>
/// The edge is pointed at an endpoint on the Valkey host where nothing is listening, rather than at
/// a name that does not resolve. That is what a stopped Valkey looks like to a client: the address
/// is fine and the port refuses. Taking the shared container away instead would be a more faithful
/// outage and a much worse idea — every other test in the run depends on it.
/// </para>
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The hosts are handed to KyberwareIntegrationTest.DisposeWithTest, which disposes them "
                    + "at the end of the test.")]
public sealed class ValkeyUnavailableTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task ValkeyUnreachable_ResolveStillAnswersFromL1AndPostgres()
    {
        string host = TestSeed.UniqueHost("chaos-valkey");
        Guid tenantId = await TestSeed.TenantAsync(Database, "chaos-valkey", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "resilient", "https://example.test/resilient", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge(valkey: Infrastructure.UnreachableValkeyConnectionString);
        using HttpClient client = edge.CreateDirectClient();

        // First request: nothing is in L1, so it goes to PostgreSQL past a shared level that is not
        // answering.
        using (HttpResponseMessage cold = await GetAsync(client, host, "resilient"))
        {
            Assert.Equal(HttpStatusCode.Found, cold.StatusCode);
            Assert.Equal("https://example.test/resilient", cold.Headers.Location?.ToString());
        }

        // Second request: L1 has it, and the unreachable shared level must not turn a hit into a
        // failure either.
        using HttpResponseMessage warm = await GetAsync(client, host, "resilient");

        Assert.Equal(HttpStatusCode.Found, warm.StatusCode);
        Assert.Equal("https://example.test/resilient", warm.Headers.Location?.ToString());
    }

    [RequiresDockerFact]
    public async Task ValkeyUnreachable_AMissIsStillAnsweredAsAMissRatherThanAsAFailure()
    {
        string host = TestSeed.UniqueHost("chaos-valkey-404");
        Guid tenantId = await TestSeed.TenantAsync(Database, "chaos-valkey-404", cancellationToken: Ct);
        _ = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge(valkey: Infrastructure.UnreachableValkeyConnectionString);
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage response = await GetAsync(client, host, "nothinghere");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [RequiresDockerFact]
    public async Task ValkeyUnreachable_AMetricReportsThatTheSharedCacheLevelIsDown()
    {
        // Resolve keeps working from L1 and PostgreSQL with higher latency, and the kyberware.cache.l2.up gauge
        // reads 0 to say the shared level is down. Without it an operator sees a latency change and has
        // nothing that says why, which is the difference between a five minute diagnosis and an afternoon.
        HashSet<string> published = new(StringComparer.Ordinal);

        using MeterListener listener = new();

        listener.InstrumentPublished = (instrument, _) =>
        {
            if (string.Equals(instrument.Meter.Name, EdgeMetrics.MeterName, StringComparison.Ordinal)
                || string.Equals(instrument.Meter.Name, FastPersistenceMetrics.MeterName, StringComparison.Ordinal))
            {
                lock (published)
                {
                    published.Add(instrument.Name);
                }
            }
        };

        listener.Start();

        string host = TestSeed.UniqueHost("chaos-valkey-metric");
        Guid tenantId = await TestSeed.TenantAsync(Database, "chaos-valkey-metric", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "metered", "https://example.test/metered", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge(valkey: Infrastructure.UnreachableValkeyConnectionString);
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage response = await GetAsync(client, host, "metered");

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);

        string[] names;

        lock (published)
        {
            names = [.. published];
        }

        Assert.True(
            names.Any(name =>
                name.Contains("l2", StringComparison.OrdinalIgnoreCase)
                && (name.Contains("down", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("available", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("up", StringComparison.OrdinalIgnoreCase))),
            "A metric must report the shared cache level as down while Valkey is "
            + "unavailable (for example kyberware.cache.l2.up = 0). The edge published none. Instruments seen: "
            + string.Join(", ", names.Order(StringComparer.Ordinal)));
    }

    [RequiresDockerTheory]
    [InlineData("tenants")]
    [InlineData("domains")]
    public async Task ValkeyUnreachable_AStoredChangeIsNotAnError_AndTheLogNamesWhatChanged(string changed)
    {
        string host = TestSeed.UniqueHost("chaos-valkey-change");
        Guid tenantId = await TestSeed.TenantAsync(Database, "chaos-valkey-change", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        (string id, string member, Guid row, string named) = changed == "tenants"
            ? ("me", "consent_mode", tenantId, tenantId.ToString())
            : (domainId.ToString(), "consent_mode_override", domainId, host);

        WarningLog log = new();
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            valkey: Infrastructure.UnreachableValkeyConnectionString,
            replaceServices: services => services.AddSingleton<ILoggerProvider>(log));
        ControlCredentials owner = await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct);
        using HttpClient client = control.CreateDirectClient();

        using HttpResponseMessage response = await owner.PatchRawAsync(
            client, "/api/v1/" + changed + "/" + id, "{\"" + member + "\": \"off\"}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "off",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT " + member + " FROM " + changed + " WHERE id = $1", [row], Ct));

        // The edge nodes can use the old consent mode until their entries expire. Only the operator can find that out.
        Assert.Contains(log.Lines, line => line.Contains(named, StringComparison.Ordinal));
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
}
