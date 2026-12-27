using System.Diagnostics.CodeAnalysis;
using System.Net;

using Kyberware.Control.Configuration;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Where the spelling of a value must be exact, and where the case makes no difference. <c>docs/api-stability.md</c> says it in
/// section 3, "Names". After <c>1.0.0-b1</c>, a stricter check would break a client.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class NamedValuesTests(KyberwareInfrastructureFixture infrastructure) : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task OnlyTheEnumerationsOfARule_AndAnEventType_MustHaveTheExactSpelling()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "named-values", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("named-values"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "named", "https://example.com/", linkId: 6000, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();

        foreach ((HttpMethod method, string path, string? body, HttpStatusCode expected) in new (HttpMethod, string, string?, HttpStatusCode)[]
        {
            (HttpMethod.Get, "analytics/breakdown?dimension=AB_BUCKET", null, HttpStatusCode.OK),
            (HttpMethod.Get, "analytics/timeseries?grain=Hour&platform=IOS&country=sk", null, HttpStatusCode.OK),
            (HttpMethod.Get, "analytics/export?report=Attribution_Quality&format=CSV", null, HttpStatusCode.OK),
            (HttpMethod.Get, "abuse-reports?status=New", null, HttpStatusCode.OK),
            (HttpMethod.Post, "links/6000/simulate", """{"platform": "IOS", "channel": "In_App_IG"}""", HttpStatusCode.OK),
            (HttpMethod.Post, "apps", """{"platform": "Android", "bundle_id": "com.example.named"}""", HttpStatusCode.Created),
            (HttpMethod.Post, "api-keys", """{"name": "ci", "role": "Viewer", "scopes": ["Links:Read"]}""", HttpStatusCode.Created),
            (HttpMethod.Patch, "domains/" + domainId, """{"consent_mode_override": "Off"}""", HttpStatusCode.OK),
            (HttpMethod.Patch, "tenants/me", """{"consent_mode": "Aggregate_Only"}""", HttpStatusCode.OK),
            (HttpMethod.Patch, "links/6000", Rules("""{"platform": ["iOS"], "country": ["sk"], "channel": ["Browser"]}""", "web", "auto"), HttpStatusCode.OK),
            (HttpMethod.Patch, "links/6000", Rules("""{"platform": ["ios"]}""", "Web", "auto"), HttpStatusCode.BadRequest),
            (HttpMethod.Patch, "links/6000", Rules("""{"platform": ["ios"]}""", "web", "Auto"), HttpStatusCode.BadRequest),
            (HttpMethod.Post, "webhooks", """{"url": "https://example.com/hook", "event_types": ["Link.Created"]}""", HttpStatusCode.BadRequest),
        })
        {
            using HttpResponseMessage response = await key.SendRawAsync(client, method, "/api/v1/" + path, body, headers: null, Ct);

            Assert.True(expected == response.StatusCode, $"{method} {path} {body}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        }

        static string Rules(string when, string action, string interstitial) =>
            $$$"""
               {"routing_rules": [
                 {"id": "a", "when": {{{when}}}, "then": {"action": "{{{action}}}", "url": "https://example.com/a", "interstitial": "{{{interstitial}}}"}},
                 {"id": "default", "then": {"action": "web", "url": "https://example.com/"}}
               ]}
               """;
    }
}
