using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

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
    [RequiresDockerFact]
    public async Task NullForAMember_IsTheSameAsAnAbsentMember_OrIsRefusedWithItsName()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "null-members", cancellationToken: Ct);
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
        List<string> different = [];
        int request = 0;

        // "#" is a number that no other request has.
        foreach ((string path, Type contract, string body) in ((string, Type, string)[])
        [
            ("/api/v1/links", typeof(CreateLinkRequest), $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/"}"""),
            ("/api/v1/links/6000/simulate", typeof(SimulateRequest), "{}"),
            ("/api/v1/links/templates", typeof(LinkTemplateRequest), """{"name": "null #"}"""),
            ("/api/v1/domains", typeof(CreateDomainRequest), """{"host": "null-#.kyberware.test"}"""),
            ("/api/v1/apps", typeof(CreateAppRequest), """{"platform": "android", "bundle_id": "test.null#"}"""),
            ("/api/v1/tenants", typeof(CreateTenantRequest), """{"slug": "null-#", "name": "Null"}"""),
            ("/api/v1/api-keys", typeof(CreateApiKeyRequest), """{"name": "Null", "role": "viewer"}"""),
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
        Guid templateId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Changed') RETURNING id", [tenantId], Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();
        string link = $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/", {{utm}}}""";
        string template = $$"""{"name": "Null", {{utm}}}""";

        using HttpResponseMessage newLink = await key.PostRawAsync(client, "/api/v1/links", link, Ct);
        using HttpResponseMessage changedLink = await key.PatchRawAsync(client, "/api/v1/links/6000", $$"""{{{utm}}}""", Ct);
        using HttpResponseMessage newTemplate = await key.PostRawAsync(client, "/api/v1/links/templates", template, Ct);
        using HttpResponseMessage changedTemplate = await key.PatchRawAsync(client, "/api/v1/links/templates/" + templateId.ToString(), template, Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[newLink, changedLink, newTemplate, changedTemplate])
        {
            string answer = await response.Content.ReadAsStringAsync(Ct);

            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, response.RequestMessage?.RequestUri + ": " + answer);
            Assert.Equal(
                """{"utm.utm_source":["The value cannot be null. Leave this parameter out."]}""",
                JsonNode.Parse(answer)!["errors"]?.ToJsonString());
        }
    }

    [RequiresDockerFact]
    public async Task AUtmParameterThatIsStoredWithNull_IsNotInAnAnswer()
    {
        // The control plane stored it until 1.0.0-a3.
        const string utm = """{"utm_source": null, "utm_medium": "email"}""";
        Guid tenantId = await TestSeed.TenantAsync(Database, "stored-null", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("stored-null"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "stored", "https://example.com/", utmJson: utm, linkId: 6000, cancellationToken: Ct);
        Guid templateId = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO campaigns (tenant_id, name, utm) VALUES ($1, 'Stored', $2::jsonb) RETURNING id",
            [tenantId, $$"""{"utm": {{utm}}, "routing_rules": [], "tags": []}"""],
            Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();

        using HttpResponseMessage link = await key.GetAsync(client, "/api/v1/links/6000", Ct);
        using HttpResponseMessage template = await key.GetAsync(client, "/api/v1/links/templates/" + templateId.ToString(), Ct);
        using HttpResponseMessage fromTemplate = await key.PostRawAsync(
            client,
            "/api/v1/links",
            $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/", "campaign_id": "{{templateId}}"}""",
            Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[link, template, fromTemplate])
        {
            string answer = await response.Content.ReadAsStringAsync(Ct);

            Assert.True(response.IsSuccessStatusCode, answer);
            Assert.Equal("""{"utm_medium":"email"}""", JsonNode.Parse(answer)!["utm"]?.ToJsonString());
        }
    }
}
