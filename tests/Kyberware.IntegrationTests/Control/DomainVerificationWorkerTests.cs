using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Domains;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>The check of the domains, each night and through the API. One server answers for each host, and no name resolves.</summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class DomainVerificationWorkerTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string WrongCompression = "a wrong compression";

    private const string HalfOfACharacter = "half of a character";

    /// <summary>
    /// A tenant decides what its server answers, and can remove its domain while the check runs. The pass goes from the oldest
    /// check to the newest one. So a domain that ends the pass is the first one again in the next night, and nobody checks the
    /// domains of the other tenants anymore.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(WrongCompression, true)]
    [InlineData(HalfOfACharacter, true)]
    [InlineData("the removal of the domain", false)]
    public async Task ADomainOfOneTenant_DoesNotStopTheCheckOfTheOthers(string what, bool staysInTheDatabase)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "nightly", cancellationToken: Ct);
        string oddHost = TestSeed.UniqueHost("nightly-odd");
        Guid odd = await TestSeed.DomainAsync(Database, tenantId, oddHost, cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, tenantId, odd, "ios", "sk.example.nightly", "ABCDE12345", cancellationToken: Ct);
        Guid other = await TestSeed.DomainAsync(
            Database, await TestSeed.TenantAsync(Database, "nightly-other", cancellationToken: Ct), TestSeed.UniqueHost("nightly-other"), cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE domains SET last_verified_at = now() - interval '1 day' WHERE id = $1", [other], Ct);

        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            settings =>
            {
                KyberwareTestSettings.RunOnly(settings, "DomainVerification");
                settings["Kyberware:Workers:DomainVerification:RunAtStartup"] = "true";
            },
            replaceServices: services => Serve(services, AnswerAsync));
        using HttpClient client = control.CreateClient();

        await Eventually.TrueAsync(
            async () => await IsCheckedAsync(other), "the check of the other domain", Ct, TimeSpan.FromSeconds(30));
        Assert.Equal(staysInTheDatabase, await IsCheckedAsync(odd));

        async Task<HttpContent> AnswerAsync(string host)
        {
            if (host == oddHost && !staysInTheDatabase)
            {
                _ = await Sql.ExecuteAsync(Database.DataSource, "DELETE FROM domains WHERE id = $1", [odd], Ct);
            }

            return FileWith(what);
        }

        async Task<bool> IsCheckedAsync(Guid domainId) => await Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM domains WHERE id = $1 AND last_verified_at > now() - interval '1 hour'",
            [domainId],
            Ct) == 1;
    }

    /// <summary>
    /// A pass can take long, and an active domain can lose its host to the owner of the host in the meantime. The results are
    /// about the host, so the domain that lost it gets none of them, and its tenant gets no event about a host of another tenant.
    /// </summary>
    [RequiresDockerFact]
    public async Task ADomainThatLosesItsHostDuringTheCheck_GetsNoResultOfThatHost()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "nightly-lost", cancellationToken: Ct);
        string lostHost = TestSeed.UniqueHost("nightly-lost");
        Guid lost = await TestSeed.DomainAsync(Database, tenantId, lostHost, cancellationToken: Ct);
        Guid other = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("nightly-kept"), cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE domains SET last_verified_at = now() - interval '1 day' WHERE id = $1", [other], Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO webhook_subscriptions (id, tenant_id, url, secret_encrypted, event_types, is_active)
            VALUES (gen_random_uuid(), $1, 'https://hooks.example.com/', '\x00', '{domain.verification_failed}', true)
            """,
            [tenantId],
            Ct);

        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            settings =>
            {
                KyberwareTestSettings.RunOnly(settings, "DomainVerification");
                settings["Kyberware:Workers:DomainVerification:RunAtStartup"] = "true";
            },
            replaceServices: services => Serve(services, async host =>
            {
                if (host == lostHost)
                {
                    _ = await Sql.ExecuteAsync(
                        Database.DataSource, "UPDATE domains SET host = id || '.invalid', is_active = false WHERE id = $1", [lost], Ct);
                }

                return FileWith(HalfOfACharacter);
            }));
        using HttpClient client = control.CreateClient();

        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM domain_verifications WHERE domain_id = $1", [other], Ct) > 0,
            "the check of the other domain",
            Ct,
            TimeSpan.FromSeconds(30));

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM domain_verifications WHERE domain_id = $1", [lost], Ct));
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM webhook_deliveries WHERE strpos(payload::text, $1) > 0", [lostHost], Ct));
    }

    /// <summary>The route that checks one domain shows such a file as a failed check. It is no error of the control plane.</summary>
    [RequiresDockerTheory]
    [InlineData(WrongCompression)]
    [InlineData(HalfOfACharacter)]
    public async Task AFileThatNobodyCanRead_IsAFailedCheckOfItsDomain(string what)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "unreadable", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("unreadable"), cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "sk.example.nightly", "ABCDE12345", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> control =
            StartControl(replaceServices: services => Serve(services, _ => Task.FromResult<HttpContent>(FileWith(what))));
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct);
        using HttpClient client = control.CreateDirectClient();

        using HttpResponseMessage answer = await key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/domains/" + domainId.ToString() + "/verify", null, null, Ct);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        using JsonDocument run = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Ct));
        JsonElement check = Assert.Single(
            run.RootElement.GetProperty("checks").EnumerateArray(), item => item.GetProperty("kind").GetString() == "aasa");
        Assert.Equal("failed", check.GetProperty("status").GetString());
    }

    private static void Serve(IServiceCollection services, Func<string, Task<HttpContent>> answer) =>
        services.AddHttpClient(DomainVerificationService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Server(answer));

    private static StreamContent FileWith(string what)
    {
        string appId = what == HalfOfACharacter ? @"\ud83d" : "ABCDE12345.sk.example.nightly";
        Stream file = new MemoryStream(Encoding.UTF8.GetBytes($$$"""{"applinks": {"details": [{"appIDs": ["{{{appId}}}"]}]}}"""));

        // .NET reads a body with the header Content-Encoding: gzip in this way.
        return new StreamContent(what == WrongCompression ? new GZipStream(file, CompressionMode.Decompress) : file);
    }

    private sealed class Server(Func<string, Task<HttpContent>> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpContent content = await answer(request.RequestUri!.Host);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request };
        }
    }
}
