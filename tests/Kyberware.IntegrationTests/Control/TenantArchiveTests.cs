using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Clients;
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

        Assert.Equal("2.0", (string?)Assert.Single(archive["manifest.json"])["schema_version"]);
        Assert.False(Assert.Single(archive["apps.ndjson"]).ContainsKey("min_app_version"));

        JsonObject link = Assert.Single(archive["links.ndjson"]);
        Assert.Equal("""{"utm_medium":"email"}""", (string?)link["utm"]);

        // A reader in JavaScript changes a number of 64 bits without an error.
        Assert.Equal("6000", (string?)link["id"]);
        Assert.Equal("6000", (string?)Assert.Single(archive["attributions.ndjson"])["link_id"]);
        Assert.Equal("6000", (string?)Assert.Single(archive["abuse_reports.ndjson"])["link_id"]);

        // One member for each value. Before, "utm" had all of them.
        Assert.All(
            archive["campaigns.ndjson"],
            campaign => Assert.Equal(
                ["id", "name", "target_url", "deeplink_path", "routing_rules", "og_meta", "utm", "tags", "created_at"],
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
                (string?)JsonNode.Parse((string)campaign["routing_rules"]!)!.AsArray().FirstOrDefault()?["then"]?["action"] ?? "[]",
                (string?)campaign["og_meta"],
                (string?)campaign["utm"],
                campaign["tags"]!.ToJsonString())));

        // The API has one spelling for each value of an enumeration. No file has the one of .NET, also not inside of a text.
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
            where dotnetNames.Contains(text)
            select file.Key + ": " + text);
    }

    [RequiresDockerFact]
    public async Task TheRulesOfTheArchive_CanBeSentBackWithoutAChange()
    {
        Fixture fixture = await SeedAsync("archive-back");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Dictionary<string, JsonObject[]> archive = await ReadAsync(fixture, client);
        string linkRules = (string)Assert.Single(archive["links.ndjson"])["routing_rules"]!;
        string campaignRules = (string)archive["campaigns.ndjson"].Single(row => (string?)row["name"] == "Winter sale")["routing_rules"]!;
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
        Assert.Equal(linkRules, (string?)Assert.Single(archive["links.ndjson"])["routing_rules"]);
        Assert.Equal(campaignRules, (string?)archive["campaigns.ndjson"].Single(row => (string?)row["name"] == "Back")["routing_rules"]);

        static async Task<string?> RulesOf(HttpResponseMessage response) =>
            JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["routing_rules"]?.ToJsonString();
    }

    [RequiresDockerFact]
    public async Task AValueThatALinkDoesNotHave_IsNull()
    {
        Fixture fixture = await SeedAsync("archive-absent");
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET target_url = ''", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        JsonObject link = Assert.Single((await ReadAsync(fixture, client))["links.ndjson"]);

        foreach (string member in new[] { "title", "target_url", "deeplink_path", "campaign_id", "starts_at" })
        {
            Assert.True(link.TryGetPropertyValue(member, out JsonNode? value), member);
            Assert.Null(value);
        }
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

        Assert.Contains("time_zone", (string?)Assert.Single(archive["links.ndjson"])["routing_rules"], StringComparison.Ordinal);

        // The first rule of the campaign has no identifier. The API does not show it, so the archive must.
        JsonObject campaign = archive["campaigns.ndjson"].Single(row => (string?)row["name"] == "Winter sale");
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""[{"when": {"platform": ["ios"]}, "then": {"action": "block"}}, {"id": "b", "then": {"action": "block"}}]"""),
            JsonNode.Parse((string)campaign["routing_rules"]!)));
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
                """[{"id":"a","when":{"weather":["rain"]},"then":{"action":"block","interstitial":"auto"}}]""", (string?)row["routing_rules"]));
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

    /// <summary>All texts of a document. A text that is a JSON document itself is read too.</summary>
    private static IEnumerable<string> TextsIn(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject members:
                return members.SelectMany(member => TextsIn(member.Value));
            case JsonArray items:
                return items.SelectMany(TextsIn);
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                string text = value.GetValue<string>();
                return text.StartsWith('{') || text.StartsWith('[') ? TextsIn(JsonNode.Parse(text)) : [text];
            default:
                return [];
        }
    }

    /// <summary>A tenant that has a row in each file.</summary>
    private async Task<Fixture> SeedAsync(string name)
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
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);

        return new Fixture(host, key);
    }

    private sealed record Fixture(KyberwareTestHost<KyberwareControlOptions> Host, ControlCredentials Key);
}
