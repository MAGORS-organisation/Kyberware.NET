using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Values of an older release that are longer than a limit of this one. <c>1.0.0-a3</c> had no limit for them, so nobody did
/// anything wrong: each part still shows and serves them, and only a request that sends such a value is refused.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class ValuesAboveALimitTests(KyberwareInfrastructureFixture infrastructure) : KyberwareIntegrationTest(infrastructure)
{
    private const string Link = "/api/v1/links/6000";

    /// <summary>Longer than each limit of a text. PostgreSQL compresses it, so the index of the short links accepts it too.</summary>
    private static readonly string Text = new('a', 5_000);

    private static readonly JsonObject Og = new()
    {
        ["title"] = Text,
        ["description"] = Text,
        ["site_name"] = Text,
        ["type"] = Text,
        ["twitter_card"] = Text,
    };

    /// <summary>More than 32 parameters, and one with more than 255 characters.</summary>
    private static readonly JsonObject Utm = new(
        [.. Enumerable.Range(1, 40).Select(i => KeyValuePair.Create($"utm_{i}", (JsonNode?)"v")), KeyValuePair.Create("utm_long", (JsonNode?)new string('u', 300))]);

    private static readonly JsonArray Fingerprints =
        [.. Enumerable.Range(1, 150).Select(i => (JsonNode)string.Join(':', i.ToString("X64", CultureInfo.InvariantCulture).Chunk(2).Select(pair => new string(pair))))];

    /// <summary>More than 64 KiB, because of a template with 80,000 characters.</summary>
    private static readonly JsonNode Rules = JsonNode.Parse($$$"""
        [
          {
            "id": "android",
            "when": {"platform": ["android"]},
            "then": {
              "action": "store_only",
              "store_url": "https://play.google.com/store/apps/details?id=a",
              "referrer_template": "{{{string.Join('&', Enumerable.Repeat("a=b", 20_000))}}}",
              "interstitial": "auto"
            }
          },
          {"id": "default", "then": {"action": "web", "url": "https://example.com/", "interstitial": "auto"}}
        ]
        """)!;

    /// <summary>What an answer and the archive have of each object.</summary>
    private static readonly Dictionary<string, JsonObject> Stored = new(StringComparer.Ordinal)
    {
        ["links"] = new()
        {
            ["title"] = Text,
            ["description"] = Text,
            ["og"] = Og.DeepClone(),
            ["utm"] = Utm.DeepClone(),
            ["routing_rules"] = Rules.DeepClone(),
        },
        ["campaigns"] = new()
        {
            ["target_url"] = "https://example.com/" + Text,
            ["deeplink_path"] = "/" + Text,
            ["og"] = Og.DeepClone(),
            ["utm"] = Utm.DeepClone(),
            ["tags"] = new JsonArray([.. Enumerable.Range(1, 40).Select(i => (JsonNode)$"tag-{i}"), Text]),
            ["routing_rules"] = new JsonArray([.. Enumerable.Range(1, 60).Select(i => JsonNode.Parse(
                $$$"""{"id": "r{{{i}}}", "when": {"platform": ["ios"]}, "then": {"action": "web", "url": "https://example.com/", "interstitial": "auto"}}"""))]),
        },
        ["domains"] = new() { ["default_og"] = Og.DeepClone() },
        ["apps"] = new()
        {
            ["store_id"] = Text,
            ["custom_scheme"] = Text,
            ["team_id"] = "MY TEAM",
            ["app_clip_bundle_id"] = "Clip",
            ["cert_fingerprints"] = Fingerprints.DeepClone(),
            ["play_signing_fingerprints"] = Fingerprints.DeepClone(),
        },
    };

    [RequiresDockerFact]
    public async Task AnAnswer_AndTheArchive_HaveThem_AndAChangeOfAnotherMemberKeepsThem()
    {
        Fixture fixture = await SeedAsync("above-answers");
        using HttpClient client = fixture.Control.CreateDirectClient();

        foreach ((string resource, string id, string otherChange) in ((string, string, string)[])
                 [
                     ("links", "6000", """{"is_active": true}"""),
                     ("campaigns", fixture.Campaign.ToString(), """{"name": "Renamed"}"""),
                     ("domains", fixture.Domain.ToString(), """{"is_default": false}"""),
                     ("apps", fixture.App.ToString(), """{"store_url": "https://example.com/store"}"""),
                 ])
        {
            string path = $"/api/v1/{resource}/{id}";
            using HttpResponseMessage read = await fixture.Key.GetAsync(client, path, Ct);
            using HttpResponseMessage listed = await fixture.Key.GetAsync(client, "/api/v1/" + resource, Ct);
            using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, path, otherChange, Ct);

            AssertStored(resource, await ReadAsync(read));
            AssertStored(resource, Assert.Single((await ReadAsync(listed))["items"]!.AsArray())!.AsObject());
            AssertStored(resource, await ReadAsync(changed));
        }

        // The change of the link made a version. An older one can have a long note.
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE link_versions SET change_note = $1", [Text], Ct);
        using HttpResponseMessage versions = await fixture.Key.GetAsync(client, Link + "/versions", Ct);
        JsonObject version = Assert.Single((await ReadAsync(versions))["items"]!.AsArray())!.AsObject();
        Assert.Equal(Text, (string?)version["change_note"]);
        AssertStored("links", version["snapshot"]!.AsObject());

        using HttpResponseMessage export = await fixture.Key.GetAsync(client, "/api/v1/exports/tenant", Ct);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        using MemoryStream file = new(await export.Content.ReadAsByteArrayAsync(Ct));
        await using ZipArchive archive = new(file, ZipArchiveMode.Read);

        foreach (string resource in Stored.Keys)
        {
            using StreamReader rows = new(archive.GetEntry(resource + ".ndjson")!.Open());
            AssertStored(resource, JsonNode.Parse(await rows.ReadToEndAsync(Ct))!.AsObject());
        }
    }

    [RequiresDockerFact]
    public async Task TheEdgeNode_ServesThem()
    {
        Fixture fixture = await SeedAsync("above-edge");
        using HttpClient visitor = StartEdge().CreateDirectClient();

        using HttpResponseMessage redirect = await VisitAsync("/old", UserAgents.DesktopChrome);
        string target = redirect.Headers.Location!.OriginalString;
        Assert.Contains("utm_40=v", target, StringComparison.Ordinal);
        Assert.Contains("utm_long=" + new string('u', 300), target, StringComparison.Ordinal);

        using HttpResponseMessage preview = await VisitAsync("/old", UserAgents.FacebookExternalHit);
        Assert.Contains($"content=\"{Text}\"", await preview.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // The store gets the pairs of the template that fit into 500 characters.
        using HttpResponseMessage store = await VisitAsync("/old", UserAgents.AndroidChrome);
        Assert.EndsWith("&referrer=a%3Db" + string.Concat(Enumerable.Repeat("%26a%3Db", 61)), store.Headers.Location!.OriginalString, StringComparison.Ordinal);

        using HttpResponseMessage association = await VisitAsync("/.well-known/assetlinks.json", UserAgents.AndroidChrome);
        JsonNode links = JsonNode.Parse(await association.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(150, links[0]!["target"]!["sha256_cert_fingerprints"]!.AsArray().Count);

        async Task<HttpResponseMessage> VisitAsync(string path, string userAgent)
        {
            using HttpRequestMessage visit = new(HttpMethod.Get, new Uri($"http://{fixture.Host}{path}"));
            visit.Headers.UserAgent.ParseAdd(userAgent);

            return await visitor.SendAsync(visit, Ct);
        }
    }

    /// <summary>The control plane checks the values of a campaign when a new link gets them, and says which member of the link is wrong.</summary>
    [RequiresDockerFact]
    public async Task ANewLink_DoesNotGetThemFromItsCampaign()
    {
        Fixture fixture = await SeedAsync("above-campaign");
        using HttpClient client = fixture.Control.CreateDirectClient();

        using HttpResponseMessage refused = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", $$"""{"domain_id": "{{fixture.Domain}}", "target_url": "https://example.com/", "campaign_id": "{{fixture.Campaign}}"}""", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(
            ["deeplink_path", "og.description", "og.site_name", "og.title", "og.twitter_card", "og.type", "tags", "utm"],
            (await ReadAsync(refused))["errors"]!.AsObject().Select(error => error.Key).Order(StringComparer.Ordinal));
    }

    private static void AssertStored(string resource, JsonObject actual)
    {
        foreach ((string member, JsonNode? expected) in Stored[resource])
        {
            Assert.True(JsonNode.DeepEquals(expected, actual[member]), $"{resource} {member}: {actual[member]?.ToJsonString() ?? "null"}");
        }
    }

    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();

    /// <summary>One object of each kind, as <c>1.0.0-a3</c> could store it.</summary>
    private async Task<Fixture> SeedAsync(string name)
    {
        string rules = JsonSerializer.Serialize(
            Rules.Deserialize<RoutingRule[]>(KyberwareJson.Default), KyberwareDomainJsonContext.Default.RoutingRuleArray);
        string host = TestSeed.UniqueHost(name);
        Guid tenant = await TestSeed.TenantAsync(Database, name, "full", Ct);
        Guid domain = await TestSeed.DomainAsync(Database, tenant, host, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenant, domain, "old", "https://example.com/", rules, Og.ToJsonString(), Utm.ToJsonString(), title: Text, linkId: 6000, cancellationToken: Ct);
        Guid app = await TestSeed.AppAsync(Database, tenant, domain, "android", "com.example.app", "MY TEAM", customScheme: Text, cancellationToken: Ct);
        string[] fingerprints = [.. Fingerprints.Select(fingerprint => (string)fingerprint!)];
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET description = $1", [Text], Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE domains SET default_og = $1::jsonb", [Og.ToJsonString()], Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE apps SET store_id = $1, appclip_bundle_id = 'Clip', cert_fingerprints = $2, play_signing_fingerprints = $2",
            [Text, fingerprints],
            Ct);
        Guid campaign = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO campaigns (tenant_id, name, utm) VALUES ($1, 'Old', $2::jsonb) RETURNING id",
            [tenant, Stored["campaigns"].ToJsonString()],
            Ct);
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();

        return new Fixture(control, await ControlCredentials.IssueApiKeyAsync(control, Database, tenant, "owner", Ct), host, domain, app, campaign);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Control, ControlCredentials Key, string Host, Guid Domain, Guid App, Guid Campaign);
}
