using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Attribution;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// <c>null</c> in the body of a request that makes a resource. A typed client sends it for a value that it does not have.
/// </summary>
/// <remarks>
/// The members come from the contract types, and so does the answer to the question whether a member can be <c>null</c>:
/// the OpenAPI document reads the same annotations. A new member is thus in this test without a change.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class NullMembersHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string WebRule = """[{"id": "default", "then": {"action": "web", "url": "https://example.com/"}}]""";

    [RequiresDockerFact]
    public async Task NullForAMember_IsTheSameAsAnAbsentMember_OrIsRefusedWithItsName()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "null-members", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("null-members"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "simulated", "https://example.com/", linkId: 6000, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(settings =>
        {
            settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString();
            settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true";
            settings["Kyberware:Webhooks:MaxSubscriptionsPerTenant"] = "100";
        });
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();
        string clickId = host.Services.GetRequiredService<IClickIdCodec>().New(DateTimeOffset.UtcNow);
        List<string> different = [];
        int request = 0;

        // "#" is a number that no other request has.
        foreach ((string path, Type contract, string body) in ((string, Type, string)[])
        [
            ("/api/v1/links", typeof(CreateLinkRequest), $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/"}"""),

            // With rules, a short link does not need its target.
            (
                "/api/v1/links",
                typeof(CreateLinkRequest),
                $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/", "routing_rules": {{WebRule}}}"""),
            ("/api/v1/links/6000/simulate", typeof(SimulateRequest), "{}"),
            ("/api/v1/campaigns", typeof(CreateCampaignRequest), """{"name": "null #"}"""),
            ("/api/v1/domains", typeof(CreateDomainRequest), """{"host": "null-#.kyberware.test"}"""),
            ("/api/v1/apps", typeof(CreateAppRequest), """{"platform": "android", "bundle_id": "test.null#"}"""),
            ("/api/v1/tenants", typeof(CreateTenantRequest), """{"slug": "null-#", "name": "Null"}"""),
            ("/api/v1/api-keys", typeof(CreateApiKeyRequest), """{"name": "Null", "role": "viewer"}"""),
            ("/api/v1/claim-codes", typeof(IssueClaimCodeRequest), $$"""{"click_id": "{{clickId}}"}"""),
            ("/api/v1/webhooks", typeof(CreateWebhookRequest), """{"url": "https://127.0.0.1/#", "event_types": ["link.created"]}"""),
        ])
        {
            string accepted = await AnswerAsync(path, body, member: null);
            Assert.StartsWith("20", accepted, StringComparison.Ordinal);

            foreach (PropertyInfo property in contract.GetProperties())
            {
                string member = JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);
                bool canBeNull = !property.IsDefined(typeof(RequiredMemberAttribute))
                    && new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable;
                string expected = canBeNull ? accepted : "400 " + member;
                string answer = await AnswerAsync(path, body, member);

                if (answer != expected)
                {
                    different.Add($"{path}: \"{member}\": null gives {answer}, not {expected}");
                }
            }
        }

        Assert.True(different.Count == 0, string.Join('\n', different));

        async Task<string> AnswerAsync(string path, string body, string? member)
        {
            string unique = body.Replace("#", (++request).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            JsonObject content = JsonNode.Parse(unique)!.AsObject();

            if (member is not null)
            {
                content[member] = null;
            }

            using HttpResponseMessage response = await key.PostRawAsync(client, path, content.ToJsonString(), Ct);
            string text = await response.Content.ReadAsStringAsync(Ct);

            return response.StatusCode == HttpStatusCode.BadRequest
                ? "400 " + string.Join(", ", JsonNode.Parse(text)!["errors"]?.AsObject().Select(error => error.Key) ?? [text])
                : ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        }
    }

    [RequiresDockerFact]
    public async Task NullForAUtmParameter_IsRefusedWithItsName()
    {
        // The document permits only a text there. If the control plane stored null, each answer would have it too.
        const string utm = """ "utm": {"utm_source": null, "utm_medium": "email"} """;
        Guid tenantId = await TestSeed.TenantAsync(Database, "null-utm", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("null-utm"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "changed", "https://example.com/", linkId: 6000, cancellationToken: Ct);
        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Changed') RETURNING id", [tenantId], Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();
        string link = $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/", {{utm}}}""";
        string campaign = $$"""{"name": "Null", {{utm}}}""";

        using HttpResponseMessage newLink = await key.PostRawAsync(client, "/api/v1/links", link, Ct);
        using HttpResponseMessage changedLink = await key.PatchRawAsync(client, "/api/v1/links/6000", $$"""{{{utm}}}""", Ct);
        using HttpResponseMessage newCampaign = await key.PostRawAsync(client, "/api/v1/campaigns", campaign, Ct);
        using HttpResponseMessage changedCampaign = await key.PatchRawAsync(client, "/api/v1/campaigns/" + campaignId.ToString(), campaign, Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[newLink, changedLink, newCampaign, changedCampaign])
        {
            string answer = await response.Content.ReadAsStringAsync(Ct);

            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, response.RequestMessage?.RequestUri + ": " + answer);
            Assert.Equal(
                """{"utm.utm_source":["The value cannot be null. Leave it out."]}""",
                JsonNode.Parse(answer)!["errors"]?.ToJsonString());
        }
    }

    [RequiresDockerTheory]
    [InlineData(
        """ "tags": ["a", null], "routing_rules": [null, {"id": "a", "when": {"platform": ["ios", null]}, "then": {"action": "block"}}] """,
        "routing_rules[0]",
        "routing_rules[1].when.platform[1]",
        "tags[1]")]
    [InlineData(""" "routing_rules": [{"id": null, "then": {"action": "block"}}] """, "routing_rules[0].id")]
    [InlineData(""" "routing_rules": [{"id": "a", "then": null}] """, "routing_rules[0].then")]
    [InlineData(
        """ "routing_rules": [{"id": "a", "when": {"ab": [{"variant": null, "percent": 50}]}, "then": {"action": "block"}}] """,
        "routing_rules[0].when.ab[0].variant")]
    public async Task NullInsideACampaign_IsRefusedWithItsName(string members, params string[] names)
    {
        // A short link refuses these values too. A campaign is not checked so strictly, but each answer has what it stores.
        // Without a member that a rule needs, nobody could read the campaign again.
        Guid tenantId = await TestSeed.TenantAsync(Database, "null-campaign", cancellationToken: Ct);
        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Changed') RETURNING id", [tenantId], Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();
        string campaign = $$"""{"name": "Null", "target_url": "https://example.com/", {{members}}}""";

        using HttpResponseMessage created = await key.PostRawAsync(client, "/api/v1/campaigns", campaign, Ct);
        using HttpResponseMessage changed = await key.PatchRawAsync(client, "/api/v1/campaigns/" + campaignId.ToString(), campaign, Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[created, changed])
        {
            string answer = await response.Content.ReadAsStringAsync(Ct);

            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, answer);
            Assert.Equal(names, JsonNode.Parse(answer)!["errors"]?.AsObject().Select(error => error.Key));
        }
    }

    [RequiresDockerFact]
    public async Task NullThatIsStored_IsNotInAnAnswer()
    {
        // The control plane stored it until 1.0.0-a3. The SDKs for iOS and Android cannot read an answer that has it.
        const string utm = """{"utm_source": null, "utm_medium": "email"}""";
        string linkHost = TestSeed.UniqueHost("stored-null");
        Guid tenantId = await TestSeed.TenantAsync(Database, "stored-null", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, linkHost, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(
            Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "stored", "https://example.com/",
            TestRules.IosAppOrStore("https://apps.apple.com/app/id1", "/promo"), utmJson: utm, linkId: 6000, cancellationToken: Ct);
        Guid installId = await TestSeed.InstallAsync(Database, tenantId, appId, "stored", "ios", Ct);
        _ = await TestSeed.AttributionAsync(Database, tenantId, installId, clickId: null, linkId: 6000, cancellationToken: Ct);
        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO campaigns (tenant_id, name, utm) VALUES ($1, 'Stored', $2::jsonb) RETURNING id",
            [tenantId, $$"""{"utm": {{utm}}, "routing_rules": [null], "tags": ["a", null]}"""],
            Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        ControlCredentials sdkKey = await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct);
        using HttpClient client = host.CreateDirectClient();

        using HttpResponseMessage link = await key.GetAsync(client, "/api/v1/links/6000", Ct);
        using HttpResponseMessage campaign = await key.GetAsync(client, "/api/v1/campaigns/" + campaignId.ToString(), Ct);
        using HttpResponseMessage fromCampaign = await key.PostRawAsync(
            client,
            "/api/v1/links",
            $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/", "campaign_id": "{{campaignId}}"}""",
            Ct);
        using HttpResponseMessage simulated = await key.PostRawAsync(
            client, "/api/v1/links/6000/simulate", """{"platform": "desktop"}""", Ct);
        using HttpResponseMessage resolved = await sdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            """{"install_id": "stored", "platform": "ios", "consent": {"analytics": true, "attribution": true}}""",
            Ct);
        using HttpResponseMessage opened = await sdkKey.PostRawAsync(
            client,
            "/v1/resolve-link",
            $$"""{"install_id": "stored", "platform": "ios", "url": "https://{{linkHost}}/stored"}""",
            Ct);

        foreach ((HttpResponseMessage response, string member) in ((HttpResponseMessage, string)[])
            [(link, "utm"), (campaign, "utm"), (fromCampaign, "utm"), (resolved, "params"), (opened, "params")])
        {
            Assert.Equal("""{"utm_medium":"email"}""", (await ReadAsync(response))[member]?.ToJsonString());
        }

        JsonNode stored = await ReadAsync(campaign);
        Assert.Equal("[]", stored["routing_rules"]?.ToJsonString());
        Assert.Equal("""["a"]""", stored["tags"]?.ToJsonString());

        // The edge node makes the URL with the same code.
        Assert.StartsWith("https://example.com/?utm_medium=email&", (string?)(await ReadAsync(simulated))["url"], StringComparison.Ordinal);

        static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
        {
            string answer = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, response.RequestMessage?.RequestUri + ": " + answer);

            return JsonNode.Parse(answer)!;
        }
    }
}
