using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The archive of a tenant, with rows as <c>1.0.0-a3</c> stored them. A tenant moves to a different installation with it, so
/// the API must accept what the archive has.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class TenantArchiveTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>One rule with each kind of value, in the form of the column: the names of .NET.</summary>
    private const string StoredRules =
        """
        [
          {
            "id": "app",
            "when": {
              "platform": ["ios", "android"], "country": ["SK"], "language": ["sk"], "channel": ["in_app_ig"],
              "os_version": {"gte": "17.0"}, "app_version": {"lt": "4.0"},
              "time_window": {"from": "2026-01-01T00:00:00+00:00", "to": "2026-12-31T23:59:59.5+00:00", "hours_utc": [8, 9], "days_of_week_utc": [1]},
              "ab": [{"variant": "a", "percent": 50}]
            },
            "then": {"action": "AppOrStore", "store_url": "https://example.com/store?a=1&b=2", "deeplink_path": "/sale", "interstitial": "Always"}
          },
          {"id": "store", "when": {"platform": ["ios"]}, "then": {"action": "StoreOnly", "store_url": "https://example.com/store", "interstitial": "Never"}},
          {"id": "blocked", "when": {"country": ["US"]}, "then": {"action": "Block", "interstitial": "Auto"}},
          {"id": "default", "then": {"action": "Web", "url": "https://example.com/", "interstitial": "Auto"}}
        ]
        """;

    [RequiresDockerFact]
    public async Task TheArchive_HasTheNamesAndTheFormOfTheApi_AlsoForWhatAnOlderReleaseStored()
    {
        Fixture fixture = await SeedAsync("archive-names");
        using HttpClient client = fixture.Host.CreateDirectClient();

        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);

        JsonObject manifest = Assert.Single(archive["manifest.json"]);
        Assert.Equal("2.0", (string?)manifest["schema_version"]);
        Assert.False(Assert.Single(archive["apps.ndjson"]).ContainsKey("min_app_version"));
        Assert.False(Assert.Single(archive["installs.ndjson"]).ContainsKey("login_key_hash"));

        // The CLI client translates these names.
        Assert.Equal(
            [
                "api_keys.hash", "sdk_keys", "api_keys.revoked_at", "webhook_subscriptions.secret_encrypted", "webhook_deliveries",
                "links.quarantined_at", "link_versions", "domain_verifications", "installs.login_key_hash", "audit_log.actor_id",
                "click_events", "sdk_events", "click_login_hints", "claim_codes", "signing_keys",
            ],
            manifest["omissions"]!.AsArray().Select(omission => ((string)omission!).Split(':')[0]));

        JsonObject link = Assert.Single(archive["links.ndjson"]);
        Assert.Equal("""{"utm_medium":"email"}""", link["utm"]?.ToJsonString());

        // A reader in JavaScript changes a number of 64 bits without an error.
        Assert.Equal("6000", (string?)link["id"]);
        Assert.Equal("6000", (string?)Assert.Single(archive["attributions.ndjson"])["link_id"]);
        Assert.Equal("6000", (string?)Assert.Single(archive["abuse_reports.ndjson"])["link_id"]);

        // One member for each value. Before, "utm" had all of them.
        Assert.All(
            archive["campaigns.ndjson"],
            campaign => Assert.Equal(
                ["id", "name", "target_url", "deeplink_path", "routing_rules", "og", "utm", "tags", "created_at"],
                campaign.Select(member => member.Key)));
        Assert.Equal(
            [
                """Flat map - - [] {} {"utm_source":"mail"} []""",
                """Winter sale https://example.com/winter /winter app_or_store {"title":"Winter"} {"utm_medium":"email"} ["winter"]""",
            ],
            archive["campaigns.ndjson"].Select(campaign => string.Join(
                ' ',
                (string?)campaign["name"],
                (string?)campaign["target_url"] ?? "-",
                (string?)campaign["deeplink_path"] ?? "-",
                (string?)campaign["routing_rules"]!.AsArray().FirstOrDefault()?["then"]?["action"] ?? "[]",
                campaign["og"]!.ToJsonString(),
                campaign["utm"]!.ToJsonString(),
                campaign["tags"]!.ToJsonString())));

        // The API has one spelling for each value of an enumeration. No file has the one of .NET. And no text holds JSON, as in the
        // database: a reader would have to read such a text a second time.
        HashSet<string> dotnetNames =
        [
            .. from type in (Type[])
               [
                   typeof(RoutingActionKind), typeof(InterstitialMode), typeof(DecisionKind), typeof(Domain.Attribution.MatchType), typeof(Platform),
                   typeof(ClientChannel), typeof(ConsentMode), typeof(AbuseReason), typeof(AbuseReportStatus),
               ]
               from name in Enum.GetNames(type)
               select name,
        ];
        Assert.Contains("AppOrStore", dotnetNames);
        Assert.Empty(
            from file in archive
            from row in file.Value
            from text in TextsIn(row)
            where dotnetNames.Contains(text) || text.StartsWith('{') || text.StartsWith('[')
            select file.Key + ": " + text);
    }

    /// <summary>
    /// A program that knows the API can read the archive: a member that both have has one name and one value. The differences that
    /// stay are in section 5 of <c>docs/api-stability.md</c>. The members come from the contract types, so a new member of an
    /// answer is in this test without a change.
    /// </summary>
    [RequiresDockerFact]
    public async Task EachFile_HasTheMembersAndTheValuesOfTheApi()
    {
        Fixture fixture = await SeedAsync("archive-api");
        Guid second = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("archive-api-second"), cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, fixture.TenantId, second, "android", "com.example.second", cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, fixture.TenantId, null, "android", "com.example.alone", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO app_domains (app_id, domain_id) SELECT id, $1 FROM apps WHERE bundle_id = 'com.example.app'",
            [second],
            Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            WITH d AS (UPDATE domains SET ownership_verified_at = now(), last_verified_at = now()),
                 a AS (UPDATE apps SET appclip_bundle_id = 'com.example.clip', cert_fingerprints = ARRAY['A'], store_id = 'id1'),
                 r AS (UPDATE abuse_reports SET reporter_email_hash = '\x01', details = 'It asks for a password')
            INSERT INTO webhook_subscriptions (tenant_id, url, secret_encrypted, event_types)
            SELECT id, 'https://example.com/hook', '\x00', ARRAY['link.created'] FROM tenants
            """,
            cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        // The archive is about one tenant, and the control plane calculates the other values of the first list.
        (string File, string Route, Type Answer, string[] OnlyInTheApi, string[] OnlyInTheArchive)[] files =
        [
            ("tenant.ndjson", "tenants/me", typeof(TenantResponse), [], ["settings"]),
            ("domains.ndjson", "domains", typeof(DomainResponse),
                ["tenant_id", "ownership_txt_host", "ownership_txt_value"], ["branding", "verification_log"]),
            ("apps.ndjson", "apps", typeof(AppResponse), ["tenant_id", "warnings"], []),
            ("campaigns.ndjson", "campaigns", typeof(CampaignResponse), [], []),
            ("links.ndjson", "links", typeof(LinkResponse), ["tenant_id", "host", "short_url", "qr_url"], []),
            ("webhooks.ndjson", "webhooks", typeof(WebhookResponse), [], []),
            ("api_keys.ndjson", "api-keys", typeof(ApiKeyResponse), [], []),
            ("abuse_reports.ndjson", "abuse-reports", typeof(AbuseReportDetailResponse), ["tenant_id"], []),
        ];
        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);
        List<string> differences = [];

        foreach ((string file, string route, Type answer, string[] onlyInTheApi, string[] onlyInTheArchive) in files)
        {
            string[] members = [.. answer.GetProperties().Select(member => JsonNamingPolicy.SnakeCaseLower.ConvertName(member.Name))];
            string[] shared = [.. members.Except(onlyInTheApi)];
            using HttpResponseMessage response = await fixture.Key.GetAsync(client, "/api/v1/" + route, Ct);
            JsonObject body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
            JsonObject[] items = body["items"] is JsonArray list ? [.. list.Select(item => item!.AsObject())] : [body];
            Assert.NotEmpty(items);
            Assert.Equal(items.Length, archive[file].Length);

            foreach (JsonObject item in items)
            {
                JsonObject row = archive[file].Single(row => (string?)row["id"] == (string?)item["id"]);
                Assert.Equal(
                    shared.Concat(onlyInTheArchive).Order(StringComparer.Ordinal),
                    row.Select(member => member.Key).Order(StringComparer.Ordinal));

                // This request used the key too, and the domains of an application have no order.
                differences.AddRange(
                    from member in shared
                    where member != "last_used_at" && Text(item, member) != Text(row, member)
                    select $"{file} {member}: {Text(item, member)} | {Text(row, member)}");
            }
        }

        Assert.Empty(differences);
        Assert.Equal([0, 1, 2], archive["apps.ndjson"].Select(app => app["domain_ids"]!.AsArray().Count).Order());
        Assert.Equal(
            ["id", "app_id", "install_id", "first_open_at", "referrer", "platform", "app_version", "created_at"],
            Assert.Single(archive["installs.ndjson"]).Select(member => member.Key));

        static string? Text(JsonObject resource, string member) => member == "domain_ids"
            ? string.Join(' ', resource[member]!.AsArray().Select(id => (string?)id).Order(StringComparer.Ordinal))
            : resource[member]?.ToJsonString();
    }

    [RequiresDockerFact]
    public async Task TheRulesOfTheArchive_CanBeSentBackWithoutAChange()
    {
        Fixture fixture = await SeedAsync("archive-back");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);
        string linkRules = Assert.Single(archive["links.ndjson"])["routing_rules"]!.ToJsonString();
        string campaignRules = archive["campaigns.ndjson"].Single(row => (string?)row["name"] == "Winter sale")["routing_rules"]!.ToJsonString();
        using HttpResponseMessage before = await fixture.Key.GetAsync(client, "/api/v1/links/6000", Ct);

        using HttpResponseMessage link = await fixture.Key.PatchRawAsync(
            client, "/api/v1/links/6000", $$"""{"routing_rules": {{linkRules}}}""", Ct);
        using HttpResponseMessage campaign = await fixture.Key.PostRawAsync(
            client, "/api/v1/campaigns", $$"""{"name": "Back", "routing_rules": {{campaignRules}}}""", Ct);

        Assert.True(link.StatusCode == HttpStatusCode.OK, await link.Content.ReadAsStringAsync(Ct));
        Assert.True(campaign.StatusCode == HttpStatusCode.Created, await campaign.Content.ReadAsStringAsync(Ct));

        // The answer has the same rules as before, and so has the next archive.
        Assert.Equal(await RulesOf(before), await RulesOf(link));
        archive = await ReadAsync(fixture, client);
        Assert.Equal(linkRules, Assert.Single(archive["links.ndjson"])["routing_rules"]?.ToJsonString());
        Assert.Equal(
            campaignRules, archive["campaigns.ndjson"].Single(row => (string?)row["name"] == "Back")["routing_rules"]?.ToJsonString());

        static async Task<string?> RulesOf(HttpResponseMessage response) =>
            JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["routing_rules"]?.ToJsonString();
    }

    [RequiresDockerFact]
    public async Task AnAbsentValue_IsNull()
    {
        // Each line of a file has the same members, so a program can make a table from it.
        Fixture fixture = await SeedAsync("archive-absent");
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET target_url = ''", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE attributions SET click_id = NULL, link_id = NULL, window_seconds = NULL", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);

        AssertNull(Assert.Single(archive["links.ndjson"]), "title", "target_url", "deeplink_path", "campaign_id", "starts_at");
        AssertNull(Assert.Single(archive["attributions.ndjson"]), "click_id", "link_id", "window_seconds");

        static void AssertNull(JsonObject row, params string[] members) => Assert.All(
            members,
            member =>
            {
                Assert.True(row.TryGetPropertyValue(member, out JsonNode? value), member);
                Assert.Null(value);
            });
    }

    [RequiresDockerFact]
    public async Task RulesThatNobodyCanRead_AreInTheArchiveAsTheyAreStored()
    {
        // Without them, the owner would not know that the short link had rules, and a copy of it would send everybody to the target.
        Fixture fixture = await SeedAsync("archive-broken");
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """UPDATE links SET routing_rules = '[{"id": "a", "when": {"time_window": {"time_zone": "Europe/Bratislava"}}, "then": {"action": "Block"}}]'""",
            cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            UPDATE campaigns SET utm = '{"routing_rules": [{"when": {"platform": ["ios"]}, "then": {"action": "block"}}, {"id": "b", "then": {"action": "block"}}]}'
            WHERE name = 'Winter sale'
            """,
            cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);

        Assert.Equal(
            "Europe/Bratislava",
            (string?)Assert.Single(archive["links.ndjson"])["routing_rules"]?[0]?["when"]?["time_window"]?["time_zone"]);

        // The first rule of the campaign has no identifier. The API does not show it, so the archive must.
        JsonObject campaign = archive["campaigns.ndjson"].Single(row => (string?)row["name"] == "Winter sale");
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""[{"when": {"platform": ["ios"]}, "then": {"action": "block"}}, {"id": "b", "then": {"action": "block"}}]"""),
            campaign["routing_rules"]));
    }

    /// <summary>An answer leaves out what the control plane cannot read. The archive must not, because its owner leaves with it.</summary>
    [RequiresDockerFact]
    public async Task OtherValuesThatNobodyCanRead_AreInTheArchiveAsTheyAreStored()
    {
        const string utm = """{"utm_source":7,"utm_medium":"email"}""";
        const string og = """{"title":"A","video_url":"https://example.com/v"}""";
        Fixture fixture = await SeedAsync("archive-values");
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE links SET utm = $1::jsonb, og_meta = $2::jsonb", [utm, og], Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE campaigns SET utm = $1::jsonb WHERE name = 'Winter sale'",
            [$$"""{"utm": {{utm}}, "og": {{og}}, "tags": "winter"}"""],
            Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);

        JsonObject campaign = archive["campaigns.ndjson"].Single(row => (string?)row["name"] == "Winter sale");
        Assert.All(
            new[] { Assert.Single(archive["links.ndjson"]), campaign },
            row =>
            {
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(utm), row["utm"]), row["utm"]?.ToJsonString());
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(og), row["og"]), row["og"]?.ToJsonString());
            });
        Assert.Equal("winter", (string?)campaign["tags"]);
    }

    [RequiresDockerFact]
    public async Task AConditionOfALaterRelease_IsInTheArchive_WithTheNamesOfTheApi()
    {
        Fixture fixture = await SeedAsync("archive-later");
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """UPDATE links SET routing_rules = '[{"id": "a", "when": {"weather": ["rain"]}, "then": {"action": "Block"}}]'""",
            cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """UPDATE campaigns SET utm = '{"routing_rules": [{"id": "a", "when": {"weather": ["rain"]}, "then": {"action": "block"}}]}'""",
            cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);

        Assert.All(
            [.. archive["links.ndjson"], .. archive["campaigns.ndjson"]],
            row => Assert.Equal(
                """[{"id":"a","when":{"weather":["rain"]},"then":{"action":"block","interstitial":"auto"}}]""",
                row["routing_rules"]?.ToJsonString()));
    }

    /// <summary>
    /// The instance operator decides about a short link of a different tenant. The archive of this tenant says so, but it does not
    /// identify the operator. An identifier can also be the one of a person in the directory of the operator.
    /// </summary>
    [RequiresDockerFact]
    public async Task ADecisionOfTheOperator_IsInTheArchive_WithoutTheIdentifierOfTheOperator()
    {
        Guid instance = await TestSeed.TenantAsync(Database, "archive-operator", cancellationToken: Ct);
        Fixture fixture = await SeedAsync("archive-decided", settings => settings["Kyberware:Control:InstanceTenantId"] = instance.ToString());
        ControlCredentials operatorKey = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, instance, "owner", Ct);
        Guid report = await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT id FROM abuse_reports", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        foreach ((string path, string body) in ((string, string)[])
        [
            ($"/api/v1/admin/abuse-reports/{report}/decision", """{"status": "confirmed", "resolution_note": "Phishing."}"""),
            ("/api/v1/admin/links/6000/quarantine", """{"reason": "Phishing."}"""),
            ("/api/v1/admin/links/6000/quarantine/release", """{"reason": "Appeal upheld."}"""),
        ])
        {
            using HttpResponseMessage decided = await operatorKey.PostRawAsync(client, path, body, Ct);
            Assert.Equal(HttpStatusCode.NoContent, decided.StatusCode);
        }

        using HttpResponseMessage own = await fixture.Key.PatchRawAsync(client, "/api/v1/links/6000", """{"title": "Winter"}""", Ct);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);

        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);

        string? ownKey = (string?)Assert.Single(archive["api_keys.ndjson"])["id"];
        Assert.Equal(
            [
                "abuse_report.decided by api_key ",
                "link.quarantined by api_key ",
                "link.released by api_key ",
                "link.updated by api_key " + ownKey,
            ],
            archive["audit_log.ndjson"].Select(entry => $"{entry["action"]} by {entry["actor_type"]} {entry["actor_id"]}"));
        Assert.Contains(
            Assert.Single(archive["manifest.json"])["omissions"]!.AsArray(),
            omission => ((string)omission!).StartsWith("audit_log.actor_id: ", StringComparison.Ordinal));

        // The operator needs the identifier, so the log keeps it.
        Assert.Equal(
            3,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM audit_log e JOIN api_keys k ON k.id = e.actor_id WHERE k.tenant_id = $1 AND e.tenant_id = $2",
                [instance, fixture.TenantId],
                Ct));
    }

    /// <summary>The rows of each file.</summary>
    private static async Task<Dictionary<string, JsonObject[]>> ReadAsync(Fixture fixture, HttpClient client)
    {
        using HttpResponseMessage response = await fixture.Key.GetAsync(client, "/api/v1/exports/tenant", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using MemoryStream buffer = new(await response.Content.ReadAsByteArrayAsync(Ct));
        using ZipArchive archive = new(buffer, ZipArchiveMode.Read);
        Dictionary<string, JsonObject[]> files = new(StringComparer.Ordinal);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using StreamReader reader = new(entry.Open());
            string text = await reader.ReadToEndAsync(Ct);
            string[] rows = entry.Name.EndsWith(".ndjson", StringComparison.Ordinal)
                ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                : [text];
            files[entry.Name] = [.. rows.Select(row => JsonNode.Parse(row)!.AsObject())];
        }

        return files;
    }

    /// <summary>All texts of a document.</summary>
    private static IEnumerable<string> TextsIn(JsonNode? node) => node switch
    {
        JsonObject members => members.SelectMany(member => TextsIn(member.Value)),
        JsonArray items => items.SelectMany(TextsIn),
        JsonValue value when value.GetValueKind() == JsonValueKind.String => [value.GetValue<string>()],
        _ => [],
    };

    /// <summary>A tenant that has a row in each file.</summary>
    private async Task<Fixture> SeedAsync(string name, Action<Dictionary<string, string?>>? configure = null)
    {
        const string utm = """{"utm_source": null, "utm_medium": "email"}""";
        const string clickId = "click-1";
        Guid tenantId = await TestSeed.TenantAsync(Database, name, "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost(name), "aggregate_only", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "stored", "https://example.com/", StoredRules, """{"title": "Our sale"}""", utm, linkId: 6000,
            cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", "ABCDE12345", cancellationToken: Ct);
        Guid installId = await TestSeed.InstallAsync(Database, tenantId, appId, "install-1", "ios", Ct);
        _ = await TestSeed.AttributionAsync(Database, tenantId, installId, clickId, 6000, cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO campaigns (tenant_id, name, utm, created_at) VALUES
                ($1, 'Flat map', '{"utm_source": "mail", "utm_medium": null}', '2026-01-01T00:00:00Z'),
                ($1, 'Winter sale', $2::jsonb, '2026-01-02T00:00:00Z')
            """,
            [
                tenantId,
                $$$"""
                {
                  "utm": {{{utm}}}, "target_url": "https://example.com/winter", "deeplink_path": "/winter",
                  "og": {"title": "Winter"}, "tags": ["winter", null],
                  "routing_rules": [
                    {
                      "id": "app", "when": {"platform": ["ios", null], "ab": [{"variant": "a", "percent": 50}, null]},
                      "then": {"action": "app_or_store", "store_url": "https://example.com/store", "interstitial": "always"}
                    },
                    {"id": "default", "then": {"action": "web", "url": "https://example.com/", "interstitial": "auto"}}
                  ]
                }
                """,
            ],
            Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason, status) VALUES (6000, $1, 'phishing', 'confirmed')",
            [tenantId],
            Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE apps SET min_app_version = '2.0' WHERE id = $1", [appId], Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE installs SET login_key_hash = '\\x01' WHERE id = $1", [installId], Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(configure);
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);

        return new Fixture(host, key, tenantId);
    }

    private sealed record Fixture(KyberwareTestHost<KyberwareControlOptions> Host, ControlCredentials Key, Guid TenantId);
}
