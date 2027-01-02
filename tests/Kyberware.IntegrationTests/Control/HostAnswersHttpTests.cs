using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// What a tenant reads about a host that it names. The resolver of the control plane can know names that exist only in the
/// network of the operator, so no route tells such a name from a name that does not resolve.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed partial class HostAnswersHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Known = "known.corp.example.com";

    private const string Unknown = "other.corp.example.com";

    [RequiresDockerFact]
    public async Task EachRouteThatNamesAHost_GivesOneAnswer()
    {
        CorporateDns dns = new();
        Guid tenant = await TestSeed.TenantAsync(Database, "host-answers", "full", Ct);
        Guid domain = await TestSeed.DomainAsync(Database, tenant, TestSeed.UniqueHost("host-answers"), cancellationToken: Ct);
        long link = await TestSeed.LinkAsync(Database, tenant, domain, "stored", "https://example.com/", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            replaceServices: services => services.AddSingleton<IHostAddressResolver>(dns));
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(control, Database, tenant, "owner", Ct);
        using HttpClient client = control.CreateDirectClient();

        // Both names had a public address when the webhooks were registered.
        Dictionary<string, string> hooks = [];
        foreach (string host in new[] { Known, Unknown })
        {
            using HttpResponseMessage created = await key.PostRawAsync(
                client, "/api/v1/webhooks", $$"""{"url": "https://{{host}}/hook", "event_types": ["link.created"]}""", Ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using JsonDocument hook = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
            hooks[host] = hook.RootElement.GetProperty("id").GetString()!;
        }

        dns.IsPublic = false;
        string[] known = await AnswersAsync(Known);
        string[] unknown = await AnswersAsync(Unknown);

        Assert.Equal(unknown, known);
        Assert.All(known, static answer => Assert.Contains(PublicHostResolver.Refusal, answer, StringComparison.Ordinal));
        Assert.Contains("\"outcome\":\"failed\"", known[^1], StringComparison.Ordinal);

        async Task<string[]> AnswersAsync(string host) =>
        [
            await ReadAsync(host, key.PostRawAsync(
                client, "/api/v1/links", $$"""{"domain_id": "{{domain}}", "slug": "target", "target_url": "https://{{host}}/"}""", Ct)),
            await ReadAsync(host, key.PostRawAsync(
                client,
                "/api/v1/links",
                $$$"""
                {"domain_id": "{{{domain}}}", "slug": "rule", "target_url": "https://example.com/",
                 "routing_rules": [{"id": "x", "then": {"action": "web", "url": "https://{{{host}}}/"}}]}
                """,
                Ct)),
            await ReadAsync(host, key.PatchRawAsync(
                client, string.Create(CultureInfo.InvariantCulture, $"/api/v1/links/{link}"), $$"""{"target_url": "https://{{host}}/"}""", Ct)),
            await ReadAsync(host, BulkAsync(
                $$$"""{"ref": "row", "link": {"domain_id": "{{{domain}}}", "slug": "bulk", "target_url": "https://{{{host}}}/"}}""")),
            await ReadAsync(host, key.PostRawAsync(
                client, "/api/v1/webhooks", $$"""{"url": "https://{{host}}/other", "event_types": ["link.created"]}""", Ct)),
            await ReadAsync(host, key.SendRawAsync(client, HttpMethod.Post, $"/api/v1/webhooks/{hooks[host]}/test", null, null, Ct)),
        ];

        async Task<HttpResponseMessage> BulkAsync(string rows)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/v1/links/bulk", UriKind.Relative));
            request.Headers.Add(KyberwareKeyAuthenticationOptions.ApiKeyHeader, key.Token);
            request.Content = new StringContent(rows, Encoding.UTF8, "application/x-ndjson");

            return await client.SendAsync(request, Ct);
        }
    }

    /// <summary>The status and the body, without the values that differ between two calls for one host.</summary>
    private static async Task<string> ReadAsync(string host, Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage answer = await call;
        string body = ValuesOfOneCall().Replace(await answer.Content.ReadAsStringAsync(Ct), "…");

        return string.Create(CultureInfo.InvariantCulture, $"{(int)answer.StatusCode} {body.Replace(host, "<host>", StringComparison.Ordinal)}");
    }

    /// <summary>The trace, the time of the answer, and the identifiers and the times in the payload of a test event.</summary>
    [GeneratedRegex("""(?<="(trace_id|traceId|elapsed_ms)":)("[^"]*"|\d+)|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}|\d{4}-\d\d-\d\dT[0-9:.]+""")]
    private static partial Regex ValuesOfOneCall();

    private sealed class CorporateDns : IHostAddressResolver
    {
        public bool IsPublic { get; set; } = true;

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
            IsPublic || host == "example.com" ? Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")])
            : host == Known ? Task.FromResult<IPAddress[]>([IPAddress.Parse("fd00::5")])
            : Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound));
    }
}
