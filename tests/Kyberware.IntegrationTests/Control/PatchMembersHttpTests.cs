using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The rule of each <c>PATCH</c>, for each member of each resource: an absent member does not change, <c>null</c> clears the
/// member, and a member that must have a value refuses <c>null</c>. The audit trail names the members of the request.
/// </summary>
/// <remarks>
/// The members come from the contract types, so a new member is in this test without a change. The whole row is compared, so
/// a request that changes a member that it does not name fails too.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class PatchMembersHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string FullLink =
        """
        {
          "title": "Full", "description": "Each member has a value", "target_url": "https://example.com/full",
          "deeplink_path": "/full", "expired_url": "https://example.com/expired", "campaign_id": "#", "tags": ["full"],
          "routing_rules": [
            {"id": "ios", "when": {"platform": ["ios"]}, "then": {"action": "block", "interstitial": "auto"}},
            {"id": "default", "then": {"action": "web", "url": "https://example.com/rule", "interstitial": "auto"}}
          ],
          "og": {"title": "Preview"}, "utm": {"utm_source": "mail"},
          "starts_at": "2026-01-01T00:00:00Z", "expires_at": "2030-01-01T00:00:00Z", "is_active": false,
          "change_note": "Full"
        }
        """;

    private const string FullApp =
        """
        {
          "team_id": "ABCDE12345", "store_id": "id1", "store_url": "https://example.com/store", "custom_scheme": "full",
          "app_clip_bundle_id": "com.example.clip", "domain_ids": ["#"],
          "cert_fingerprints": ["AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"],
          "play_signing_fingerprints": ["BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"]
        }
        """;

    private const string LinkRow =
        "SELECT to_jsonb(l) - 'version' - 'updated_at' - 'og_meta' || jsonb_build_object('og', l.og_meta) FROM links AS l";

    /// <summary>Without rules, each client gets the target of the short link.</summary>
    private const string ClearedLink =
        """
        {
          "routing_rules": [{"id": "default", "then": {"action": "Web", "url": "https://example.com/full", "interstitial": "Auto"}}],
          "og": {}, "utm": {}, "tags": []
        }
        """;

    private const string AppRow =
        """
        SELECT to_jsonb(a) - 'appclip_bundle_id' || jsonb_build_object(
            'app_clip_bundle_id', a.appclip_bundle_id,
            'domain_ids', ARRAY(SELECT domain_id FROM app_domains WHERE app_id = a.id))
        FROM apps AS a
        """;

    private const string ClearedApp = """{"cert_fingerprints": [], "play_signing_fingerprints": [], "domain_ids": []}""";

    private const string FullCampaign =
        """
        {
          "name": "Full", "target_url": "https://example.com/full", "deeplink_path": "/full", "tags": ["full"],
          "routing_rules": [{"id": "default", "then": {"action": "web", "url": "https://example.com/rule", "interstitial": "auto"}}],
          "og": {"title": "Preview"}, "utm": {"utm_source": "mail"}
        }
        """;

    [RequiresDockerFact]
    public async Task NullClearsAMember_AndAnAbsentMemberStays_AndTheTrailNamesTheMember()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "patch-members", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("patch-members"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "changed", "https://example.com/", linkId: 6000, cancellationToken: Ct);
        Guid iosId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.ios", cancellationToken: Ct);
        Guid androidId = await TestSeed.AppAsync(Database, tenantId, domainId, "android", "com.example.android", cancellationToken: Ct);
        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Assigned') RETURNING id", [tenantId], Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            settings => settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString());
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();

        Resource[] resources =
        [
            new(
                "links/6000",
                typeof(UpdateLinkRequest),
                FullLink.Replace("#", campaignId.ToString(), StringComparison.Ordinal),
                LinkRow,
                ClearedLink),
            new(
                "apps/" + androidId,
                typeof(UpdateAppRequest),
                FullApp.Replace("#", domainId.ToString(), StringComparison.Ordinal),
                AppRow,
                ClearedApp),

            // iOS reads no association file that has an application without a team.
            new(
                "apps/" + iosId,
                typeof(UpdateAppRequest),
                FullApp.Replace("#", domainId.ToString(), StringComparison.Ordinal),
                AppRow,
                ClearedApp,
                Refused: "team_id"),
            new(
                "campaigns/" + campaignId,
                typeof(UpdateCampaignRequest),
                FullCampaign,
                "SELECT to_jsonb(c) - 'utm' || c.utm FROM campaigns AS c",
                """{"routing_rules": [], "utm": {}, "tags": []}"""),
            new(
                "domains/" + domainId,
                typeof(UpdateDomainRequest),
                """{"is_default": true, "is_active": true, "consent_mode_override": "off", "default_og": {"title": "Preview"}}""",
                "SELECT to_jsonb(d) FROM domains AS d",
                """{"default_og": {}}"""),
            new(
                "tenants/" + tenantId,
                typeof(UpdateTenantRequest),
                """{"name": "Full", "consent_mode": "full", "status": "active"}""",
                "SELECT to_jsonb(t) FROM tenants AS t"),
        ];

        List<string> different = [];

        foreach (Resource resource in resources)
        {
            JsonObject full = JsonNode.Parse(resource.Full)!.AsObject();
            JsonObject cleared = JsonNode.Parse(resource.Cleared)!.AsObject();
            Dictionary<string, PropertyInfo> members = resource.Contract.GetProperties()
                .ToDictionary(property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name), StringComparer.Ordinal);
            Assert.Equal(members.Keys.Order(StringComparer.Ordinal), full.Select(member => member.Key).Order(StringComparer.Ordinal));

            foreach ((string member, PropertyInfo property) in members)
            {
                bool inTheRow = member != "change_note";
                bool refused = resource.Refused == member || !CanBeNull(property);

                // An empty text is the same as null, also where both are refused.
                JsonNode?[] empties = property.PropertyType == typeof(Change<string>) ? [null, string.Empty] : [null];

                foreach (JsonNode? empty in empties)
                {
                    Assert.Equal("200", await PatchAsync(resource, full));
                    JsonObject before = await RowAsync(resource);
                    Assert.True(!inTheRow || before.ContainsKey(member), resource.Path + " has no value for " + member);

                    JsonObject expected = before.DeepClone().AsObject();

                    if (inTheRow && !refused)
                    {
                        _ = expected.Remove(member);

                        if (cleared[member] is { } stored)
                        {
                            expected[member] = stored.DeepClone();
                        }
                    }

                    string status = await PatchAsync(resource, new JsonObject { [member] = empty?.DeepClone() });
                    JsonObject after = await RowAsync(resource);

                    if (status != (refused ? "400 " + member : "200"))
                    {
                        different.Add($"{resource.Path}: {member} = {empty?.ToJsonString() ?? "null"} gives {status}");
                    }

                    if (!JsonNode.DeepEquals(expected, after))
                    {
                        different.Add($"{resource.Path}: {member} = {empty?.ToJsonString() ?? "null"} leaves {after.ToJsonString()}");
                    }

                    // The entry of a tenant has the old and the new values in place of the names. Each member of a tenant must have a value.
                    if (!refused && await FieldsAsync(resource) is var fields && fields != (inTheRow ? member : string.Empty))
                    {
                        different.Add($"{resource.Path}: {member} = {empty?.ToJsonString() ?? "null"} is in the trail as '{fields}'");
                    }
                }
            }
        }

        Assert.True(different.Count == 0, string.Join('\n', different));

        async Task<string> PatchAsync(Resource resource, JsonObject body)
        {
            using HttpResponseMessage response = await key.PatchRawAsync(client, "/api/v1/" + resource.Path, body.ToJsonString(), Ct);
            string text = await response.Content.ReadAsStringAsync(Ct);

            return response.StatusCode == HttpStatusCode.BadRequest
                ? "400 " + string.Join(", ", JsonNode.Parse(text)!["errors"]?.AsObject().Select(error => error.Key) ?? [text])
                : ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        }

        async Task<JsonObject> RowAsync(Resource resource) =>
            JsonNode.Parse((await Sql.ScalarAsync<string>(
                Database.DataSource, $"SELECT jsonb_strip_nulls(({resource.Row} WHERE id::text = $1))::text", [resource.Id], Ct))!)!.AsObject();

        async Task<string?> FieldsAsync(Resource resource) =>
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT metadata->>'fields' FROM audit_log WHERE subject_id = $1 ORDER BY occurred_at DESC LIMIT 1",
                [resource.Id],
                Ct);
    }

    /// <summary>A client can read each value that it can set, already in the answer to the first request.</summary>
    [RequiresDockerFact]
    public async Task TheAnswerToANewResource_HasEachMemberOfTheRequest()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "answer-members", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("answer-members"), cancellationToken: Ct);
        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Assigned') RETURNING id", [tenantId], Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(settings =>
        {
            settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString();
            settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true";
        });
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();

        JsonObject link = Body(FullLink.Replace("#", campaignId.ToString(), StringComparison.Ordinal));
        link["domain_id"] = domainId;
        link["slug"] = "answer-members";
        _ = link.Remove("change_note");

        // An answer has these values in one form.
        link["starts_at"] = "2026-01-01T00:00:00+00:00";
        link["expires_at"] = "2030-01-01T00:00:00+00:00";
        JsonObject app = Body(FullApp.Replace("#", domainId.ToString(), StringComparison.Ordinal));
        app["platform"] = "ios";
        app["bundle_id"] = "com.example.answer";
        app["cert_fingerprints"] = new JsonArray(string.Join(':', Enumerable.Repeat("AA", 32)));
        app["play_signing_fingerprints"] = new JsonArray(string.Join(':', Enumerable.Repeat("BB", 32)));

        (string Path, Type Contract, JsonObject Body)[] requests =
        [
            ("campaigns", typeof(CreateCampaignRequest), Body(FullCampaign)),
            ("links", typeof(CreateLinkRequest), link),
            ("apps", typeof(CreateAppRequest), app),
            ("domains", typeof(CreateDomainRequest),
                Body("""{"host": "answer.example.com", "is_default": true, "consent_mode_override": "off", "default_og": {"title": "Preview"}}""")),
            ("api-keys", typeof(CreateApiKeyRequest),
                Body("""{"name": "Full", "role": "editor", "scopes": ["links:read"], "expires_at": "2030-01-01T00:00:00+00:00"}""")),
            ("tenants", typeof(CreateTenantRequest), Body("""{"slug": "answer-other", "name": "Full", "consent_mode": "full"}""")),
            ("webhooks", typeof(CreateWebhookRequest),
                Body("""{"url": "https://example.com/hook", "event_types": ["link.created"], "is_active": true}""")),
        ];

        foreach ((string path, Type contract, JsonObject body) in requests)
        {
            Assert.Equal(
                contract.GetProperties().Select(property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name)).Order(StringComparer.Ordinal),
                body.Select(member => member.Key).Order(StringComparer.Ordinal));

            using HttpResponseMessage response = await key.PostRawAsync(client, "/api/v1/" + path, body.ToJsonString(), Ct);
            string text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, path + ": " + text);
            JsonObject answer = Body(text);

            Assert.Equal(
                body.Select(member => $"{path}.{member.Key}: {member.Value?.ToJsonString()}"),
                body.Select(member => $"{path}.{member.Key}: {answer[member.Key]?.ToJsonString()}"));
        }

        static JsonObject Body(string json) => JsonNode.Parse(json)!.AsObject();
    }

    /// <summary>
    /// Without the override, the consent mode of the tenant applies, and it can be a wider one. The trail must be able to say
    /// who removed the stricter mode, when, and which one it was.
    /// </summary>
    [RequiresDockerFact]
    public async Task ANewConsentOverrideOfADomain_IsInTheTrail_WithTheOldAndTheNewMode()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "patch-consent", "full", Ct);
        string host = TestSeed.UniqueHost("patch-consent");
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, "off", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct);
        using HttpClient client = control.CreateDirectClient();

        foreach (string body in new[]
        {
            """{"consent_mode_override": null}""",
            """{"consent_mode_override": ""}""",
            """{"consent_mode_override": "aggregate_only", "is_default": true}""",
            """{"consent_mode_override": "off"}""",
            """{"is_default": true}""",
        })
        {
            using HttpResponseMessage response = await key.PatchRawAsync(client, "/api/v1/domains/" + domainId, body, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(
            [
                "consent_mode_override: off -> none",
                "consent_mode_override: ",
                "is_default,consent_mode_override: none -> aggregate_only",
                "consent_mode_override: aggregate_only -> off",
                "is_default: ",
            ],
            await Sql.StringsAsync(
                Database.DataSource,
                """
                SELECT (metadata->>'fields') || ': '
                    || coalesce((metadata->>'consent_mode_override_from') || ' -> ' || (metadata->>'consent_mode_override_to'), '')
                FROM audit_log WHERE action = 'domain.updated' AND metadata->>'host' = $1 ORDER BY occurred_at
                """,
                [host],
                Ct));
    }

    [RequiresDockerFact]
    public async Task AClearedMember_IsAbsentInTheAnswer_AndNamedInTheTrail()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "patch-null", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("patch-null"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "ends", "https://example.com/", expiresAt: DateTimeOffset.UtcNow.AddDays(1), title: "Summer",
            linkId: 6000, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        using HttpClient client = host.CreateDirectClient();

        using HttpResponseMessage cleared = await key.PatchRawAsync(
            client, "/api/v1/links/6000", """{"expires_at": null, "campaign_id": null, "title": "Autumn"}""", Ct);
        using HttpResponseMessage refused = await key.PatchRawAsync(
            client, "/api/v1/links/6000", """{"target_url": null, "title": "Winter"}""", Ct);

        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        JsonObject link = JsonNode.Parse(await cleared.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.Equal("Autumn", (string?)link["title"]);
        Assert.Equal("https://example.com/", (string?)link["target_url"]);
        Assert.False(link.ContainsKey("expires_at"));
        Assert.False(link.ContainsKey("campaign_id"));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        JsonNode problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(ProblemCodes.ValidationFailed, (string?)problem["type"]);
        Assert.Equal(
            """{"target_url":["The value cannot be null. Leave the member out if it must not change."]}""",
            problem["errors"]?.ToJsonString());

        // The refused request left no version and no entry.
        Assert.Equal(
            ["2"],
            await Sql.StringsAsync(Database.DataSource, "SELECT version::text FROM link_versions WHERE link_id = 6000", cancellationToken: Ct));
        Assert.Equal(
            ["title,campaign_id,expires_at"],
            await Sql.StringsAsync(
                Database.DataSource, "SELECT metadata->>'fields' FROM audit_log WHERE action = 'link.updated'", cancellationToken: Ct));
    }

    /// <summary>Whether the type of a member permits <c>null</c>, as the OpenAPI document says it.</summary>
    private static bool CanBeNull(PropertyInfo property) =>
        property.PropertyType is { IsGenericType: true } type && type.GetGenericArguments()[0].IsValueType
            ? Nullable.GetUnderlyingType(type.GetGenericArguments()[0]) is not null
            : new NullabilityInfoContext().Create(property) is var info
                && (info.GenericTypeArguments is [{ } value] ? value : info).WriteState == NullabilityState.Nullable;

    /// <param name="Path">The path below <c>/api/v1/</c>, which ends with the identifier.</param>
    /// <param name="Contract">The type of the body.</param>
    /// <param name="Full">A body that has a value for each member.</param>
    /// <param name="Row">Reads what is stored, with the names of the members.</param>
    /// <param name="Cleared">What is stored for a cleared member. A member that is not here has no value then.</param>
    /// <param name="Refused">A member that must have a value here, although its type permits <c>null</c>.</param>
    private sealed record Resource(
        string Path, Type Contract, string Full, string Row, string Cleared = "{}", string? Refused = null)
    {
        public string Id => Path[(Path.IndexOf('/', StringComparison.Ordinal) + 1)..];
    }
}
