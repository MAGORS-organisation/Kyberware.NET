using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Domains;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>The nightly check of the domains, with a server that answers for each host. The names do not resolve.</summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class DomainVerificationWorkerTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>
    /// A tenant decides what its server answers, and can remove its domain while the check runs. The pass goes from the oldest
    /// check to the newest one. So a domain that ends the pass is the first one again in the next night, and nobody checks the
    /// domains of the other tenants anymore.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("a wrong compression", true)]
    [InlineData("half of a character", true)]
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
            replaceServices: services => services.AddHttpClient(DomainVerificationService.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new Server(AnswerAsync)));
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

            string appId = what == "half of a character" ? @"\ud83d" : "ABCDE12345.sk.example.nightly";
            Stream file = new MemoryStream(Encoding.UTF8.GetBytes($$$"""{"applinks": {"details": [{"appIDs": ["{{{appId}}}"]}]}}"""));

            // .NET reads a body with the header Content-Encoding: gzip in this way.
            return new StreamContent(what == "a wrong compression" ? new GZipStream(file, CompressionMode.Decompress) : file);
        }

        async Task<bool> IsCheckedAsync(Guid domainId) => await Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM domains WHERE id = $1 AND last_verified_at > now() - interval '1 hour'",
            [domainId],
            Ct) == 1;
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
