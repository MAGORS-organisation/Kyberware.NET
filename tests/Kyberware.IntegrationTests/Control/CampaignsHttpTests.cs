using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The campaigns through HTTP against a real PostgreSQL. A campaign gives a new short link its target, rules, tags and UTM
/// parameters, and all its values are in one JSON column, also the ones that an older release stored there.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class CampaignsHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Campaigns = "/api/v1/campaigns";

    [RequiresDockerFact]
    public async Task ACampaign_IsCreated_Read_Listed_Changed_AndDeleted()
    {
        Fixture fixture = await SeedAsync("campaigns-crud");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            Campaigns,
            """
            {
              "name": "  Winter sale  ",
              "target_url": " https://example.com/winter ",
              "deeplink_path": "",
              "tags": ["winter"],
              "utm": {"utm_source": "newsletter", "utm_campaign": "winter"}
            }
            """,
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonObject answer = await ReadAsync(created);
        string path = Campaigns + "/" + (string?)answer["id"];
        Assert.Equal(path, created.Headers.Location?.ToString());
        Assert.Equal("Winter sale", (string?)answer["name"]);
        Assert.Equal("https://example.com/winter", (string?)answer["target_url"]);
        Assert.False(answer.ContainsKey("deeplink_path"));
        Assert.Equal("[]", answer["routing_rules"]?.ToJsonString());
        Assert.Equal("{}", answer["og"]?.ToJsonString());

        using HttpResponseMessage found = await fixture.Key.GetAsync(client, path, Ct);
        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, Campaigns, Ct);
        JsonObject campaign = await ReadAsync(found);
        AssertSame(campaign, Assert.Single((await ReadAsync(listed))["items"]!.AsArray()));

        // The database stores a time with fewer digits than the first answer has.
        answer["created_at"] = campaign["created_at"]?.DeepClone();
        AssertSame(campaign, answer);

        // Each member that is not in the body stays.
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, path, """{"tags": ["winter", "2026"]}""", Ct);
        campaign["tags"] = new JsonArray("winter", "2026");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        AssertSame(campaign, await ReadAsync(changed));

        using HttpResponseMessage deleted = await fixture.Key.DeleteAsync(client, path, Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])
        [
            await fixture.Key.GetAsync(client, path, Ct),
            await fixture.Key.PatchRawAsync(client, path, """{"name": "Again"}""", Ct),
            await fixture.Key.DeleteAsync(client, path, Ct),
        ])
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ProblemCodes.NotFound, (string?)(await ReadAsync(response))["type"]);
            response.Dispose();
        }
    }

    [RequiresDockerTheory]
    [InlineData("""{"name": "   "}""", "name")]
    [InlineData("""{"name": "a\u0000b"}""", "name")]
    [InlineData("""{"name": "a\nb"}""", "name")]
    [InlineData("""{"name": "ok", "og": {"image_url": "javascript:alert(1)"}}""", "og.image_url")]
    [InlineData("""{"name": "", "tags": [null], "utm": {"utm_source": null}}""", "utm.utm_source", "tags[0]", "name")]
    public async Task AValueThatCannotBeStored_IsRefusedWithItsName_InPostAndPatch(string body, params string[] members)
    {
        Fixture fixture = await SeedAsync("campaigns-refused");
        Guid id = await InsertAsync(fixture.TenantId, "Kept", """{"utm": {"utm_source": "kept"}}""");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(client, Campaigns, body, Ct);
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, body, Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[created, changed])
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            JsonObject problem = await ReadAsync(response);
            Assert.Equal(ProblemCodes.ValidationFailed, (string?)problem["type"]);
            Assert.Equal(members, problem["errors"]!.AsObject().Select(error => error.Key));
        }

        Assert.Equal(
            ["""Kept {"utm": {"utm_source": "kept"}}"""],
            await Sql.StringsAsync(Database.DataSource, "SELECT name || ' ' || utm::text FROM campaigns", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task RoutingRulesThatAreTogetherTooLong_AreRefused_InPostAndPatch()
    {
        // Nobody checks the form of these rules before a short link uses them, so no other check limits this text.
        Fixture fixture = await SeedAsync("campaigns-long-rules");
        Guid id = await InsertAsync(fixture.TenantId, "Kept", "{}");
        using HttpClient client = fixture.Host.CreateDirectClient();
        string longId = new('i', RoutingRuleValidator.MaxJsonBytes);
        string body = $$$"""{"name": "Long", "routing_rules": [{"id": "{{{longId}}}", "then": {"action": "block"}}]}""";

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(client, Campaigns, body, Ct);
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, body, Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[created, changed])
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("routing_rules", Assert.Single((await ReadAsync(response))["errors"]!.AsObject()).Key);
        }
    }

    /// <summary>The OpenAPI document says that only the number and the size of the rules have a limit here.</summary>
    [RequiresDockerFact]
    public async Task ALongTextInARoutingRule_IsStored_ButNoLinkGetsIt()
    {
        Fixture fixture = await SeedAsync("campaigns-long-text-in-a-rule");
        using HttpClient client = fixture.Host.CreateDirectClient();
        string template = new('t', RoutingRuleValidator.MaxReferrerTemplateLength + 1);
        string rule = $$$"""{"id": "default", "then": {"action": "store_only", "store_url": "https://example.com/", "referrer_template": "{{{template}}}"}}""";

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, Campaigns, $$"""{"name": "Long", "target_url": "https://example.com/", "routing_rules": [{{rule}}]}""", Ct);
        JsonObject campaign = await ReadAsync(created);
        Assert.True(created.StatusCode == HttpStatusCode.Created, campaign.ToJsonString());
        Assert.Equal(template, (string?)campaign["routing_rules"]?[0]?["then"]?["referrer_template"]);

        using HttpResponseMessage refused = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": "", "campaign_id": "{{(string?)campaign["id"]}}"}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(
            "routing_rules[0].then.referrer_template", Assert.Single((await ReadAsync(refused))["errors"]!.AsObject()).Key);
    }

    [RequiresDockerFact]
    public async Task AViewer_ReadsCampaigns_AndCannotChangeThem()
    {
        Fixture fixture = await SeedAsync("campaigns-viewer");
        Guid id = await InsertAsync(fixture.TenantId, "Kept", "{}");
        ControlCredentials viewer = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "viewer", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage listed = await viewer.GetAsync(client, Campaigns, Ct);
        using HttpResponseMessage created = await viewer.PostRawAsync(client, Campaigns, """{"name": "Nope"}""", Ct);
        using HttpResponseMessage changed = await viewer.PatchRawAsync(client, Campaigns + "/" + id, """{"name": "Nope"}""", Ct);
        using HttpResponseMessage deleted = await viewer.DeleteAsync(client, Campaigns + "/" + id, Ct);

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, changed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deleted.StatusCode);
        Assert.Equal(["Kept"], await Sql.StringsAsync(Database.DataSource, "SELECT name FROM campaigns", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task ACampaignOfAnotherTenant_IsNotFound_AndStaysAsItIs()
    {
        Fixture fixture = await SeedAsync("campaigns-tenant");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "campaigns-tenant-other", cancellationToken: Ct);
        Guid theirs = await InsertAsync(otherTenant, "Theirs", """{"utm": {"utm_source": "theirs"}}""");
        long link = await TestSeed.LinkAsync(
            Database, fixture.TenantId, fixture.DomainId, "mine", "https://example.com/", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = Campaigns + "/" + theirs;
        string assignment = $$"""{"campaign_id": "{{theirs}}"}""";

        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, Campaigns, Ct);
        using HttpResponseMessage read = await fixture.Key.GetAsync(client, path, Ct);
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, path, """{"name": "Mine"}""", Ct);
        using HttpResponseMessage deleted = await fixture.Key.DeleteAsync(client, path, Ct);
        using HttpResponseMessage assigned = await fixture.Key.PatchRawAsync(
            client, "/api/v1/links/" + link.ToString(CultureInfo.InvariantCulture), assignment, Ct);

        Assert.Empty((await ReadAsync(listed))["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, changed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, assigned.StatusCode);
        Assert.Equal(
            ["""Theirs {"utm": {"utm_source": "theirs"}}"""],
            await Sql.StringsAsync(Database.DataSource, "SELECT name || ' ' || utm::text FROM campaigns", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task AFlatMapOfUtmParameters_IsStillACampaign_AlsoAfterAChange()
    {
        // The column had only these parameters before a campaign had other values.
        Fixture fixture = await SeedAsync("campaigns-flat");
        Guid id = await InsertAsync(fixture.TenantId, "Old", """{"utm_source": "mail", "utm_medium": "email"}""");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage renamed = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, """{"name": "Renamed"}""", Ct);
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(
            client, Campaigns + "/" + id, """{"target_url": "https://example.com/"}""", Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[renamed, changed])
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonObject campaign = await ReadAsync(response);
            Assert.Equal("Renamed", (string?)campaign["name"]);
            AssertSame(new JsonObject { ["utm_source"] = "mail", ["utm_medium"] = "email" }, campaign["utm"]);
        }

        Assert.Equal("https://example.com/", (string?)(await ReadAsync(changed))["target_url"]);
    }

    [RequiresDockerFact]
    public async Task ACampaignThatWasStoredWithOnlyTexts_KeepsItsTarget_InAnAnswer_AfterAChange_AndInANewLink()
    {
        // 1.0.0-a3 stored this for a request with null for utm, routing_rules and tags.
        Fixture fixture = await SeedAsync("campaigns-texts");
        Guid id = await InsertAsync(fixture.TenantId, "Texts", """{"target_url": "https://example.com/winter", "deeplink_path": "/winter"}""");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage found = await fixture.Key.GetAsync(client, Campaigns + "/" + id, Ct);
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, """{"tags": ["new"]}""", Ct);
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": "", "campaign_id": "{{id}}"}""", Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[found, changed, created])
        {
            JsonObject answer = await ReadAsync(response);
            Assert.True(response.IsSuccessStatusCode, answer.ToJsonString());
            Assert.Equal("https://example.com/winter", (string?)answer["target_url"]);
            Assert.Equal("/winter", (string?)answer["deeplink_path"]);
            Assert.Equal("{}", answer["utm"]?.ToJsonString());
        }

        AssertSame(
            JsonNode.Parse("""{"target_url": "https://example.com/winter", "deeplink_path": "/winter", "tags": ["new"], "utm": {}}""")!,
            JsonNode.Parse(await DocumentAsync(id)));
    }

    [RequiresDockerFact]
    public async Task APatch_LeavesEachOtherMemberAsItIsStored_AlsoWhenNobodyCanReadIt()
    {
        // A later release, or a change in the database, can store what this release cannot read.
        const string stored =
            """
            {
              "utm": {"utm_source": "kept"}, "target_url": "https://example.com/kept", "tags": "a",
              "routing_rules": [{"id": "ios", "then": {"action": "teleport"}}, {"id": "default", "then": {"action": "web", "url": "https://example.com/"}}]
            }
            """;
        Fixture fixture = await SeedAsync("campaigns-unreadable");
        Guid id = await InsertAsync(fixture.TenantId, "Old", stored);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage renamed = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, """{"name": "New"}""", Ct);
        JsonNode? afterTheName = JsonNode.Parse(await DocumentAsync(id));
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, """{"deeplink_path": "/new"}""", Ct);

        JsonObject expected = JsonNode.Parse(stored)!.AsObject();
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        AssertSame(expected, afterTheName);
        expected["deeplink_path"] = "/new";
        AssertSame(expected, JsonNode.Parse(await DocumentAsync(id)));

        // The answer has what can be read.
        JsonObject campaign = await ReadAsync(changed);
        Assert.Equal("New", (string?)campaign["name"]);
        Assert.Equal("https://example.com/kept", (string?)campaign["target_url"]);
        Assert.Equal("/new", (string?)campaign["deeplink_path"]);
        Assert.Equal(["default"], campaign["routing_rules"]!.AsArray().Select(rule => (string?)rule?["id"]));
        Assert.Equal("[]", campaign["tags"]?.ToJsonString());
    }

    /// <summary>Without the rule, the new short link would serve clients that the campaign blocks, and nobody would notice.</summary>
    [RequiresDockerTheory]
    [InlineData("""{"id": "first", "when": {"country": ["US"], "weather": ["rain"]}, "then": {"action": "block"}}""")]
    [InlineData("""{"id": "first", "when": {"country": [null]}, "then": {"action": "block"}}""")]
    [InlineData("""{"when": {"country": ["US"]}, "then": {"action": "block"}}""")]
    public async Task ANewLink_DoesNotLeaveOutARuleOfItsCampaign_ThatNobodyCanRead(string rule)
    {
        Fixture fixture = await SeedAsync("campaigns-rule-lost");
        Guid id = await InsertAsync(
            fixture.TenantId,
            "Later",
            $$$"""
               {
                 "utm": {"utm_source": "kept"}, "target_url": "https://example.com/kept",
                 "routing_rules": [{{{rule}}}, {"id": "default", "then": {"action": "web", "url": "https://example.com/"}}]
               }
               """);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string request = $$"""{"domain_id": "{{fixture.DomainId}}", "campaign_id": "{{id}}", "target_url": "", "routing_rules": """;

        using HttpResponseMessage refused = await fixture.Key.PostRawAsync(client, "/api/v1/links", request + "[]}", Ct);
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", request + """[{"id": "own", "then": {"action": "web", "url": "https://example.com/own"}}]}""", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(["campaign_id"], (await ReadAsync(refused))["errors"]!.AsObject().Select(error => error.Key));

        // The rules of the request replace the ones of the campaign. The other values of the campaign apply.
        JsonObject link = await ReadAsync(created);
        Assert.True(created.StatusCode == HttpStatusCode.Created, link.ToJsonString());
        Assert.Equal(["own"], link["routing_rules"]!.AsArray().Select(own => (string?)own?["id"]));
        Assert.Equal("https://example.com/kept", (string?)link["target_url"]);
    }

    [RequiresDockerFact]
    public async Task ACampaignWithANumberThatHasNoName_DoesNotHideTheOthers()
    {
        // The control plane accepted such a number until 1.0.0-a3. It refuses it now, but it can still give it back, as a text.
        Fixture fixture = await SeedAsync("campaigns-number");
        using HttpClient client = fixture.Host.CreateDirectClient();
        const string rules = """[{"id": "default", "then": {"action": "web", "url": "https://example.com/", "interstitial": 9}}]""";
        using HttpResponseMessage refused = await fixture.Key.PostRawAsync(
            client, Campaigns, $$"""{"name": "New", "routing_rules": {{rules}}}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        Guid id = await InsertAsync(fixture.TenantId, "Old", $$"""{"utm": {}, "routing_rules": {{rules}}, "tags": []}""");
        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, Campaigns, Ct);
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, """{"tags": ["a"]}""", Ct);

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("9", (string?)(await ReadAsync(changed))["routing_rules"]?[0]?["then"]?["interstitial"]);
    }

    [RequiresDockerFact]
    public async Task ALinkCreatedFromACampaign_GetsItsTarget_Og_Rules_DeeplinkPath_Tags_AndUtm()
    {
        Fixture fixture = await SeedAsync("campaigns-apply");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage campaign = await fixture.Key.PostRawAsync(
            client,
            Campaigns,
            """
            {
              "name": "Autumn",
              "target_url": "https://example.com/campaign",
              "og": {"title": "Our autumn"},
              "deeplink_path": "/autumn",
              "tags": ["autumn"],
              "utm": {"utm_source": "newsletter"},
              "routing_rules": [
                {"id": "ios-store", "when": {"platform": ["ios"]}, "then": {"action": "store_only", "store_url": "https://example.com/store"}},
                {"id": "default", "then": {"action": "web", "url": "https://example.com/autumn"}}
              ]
            }
            """,
            Ct);
        Assert.Equal(HttpStatusCode.Created, campaign.StatusCode);
        string? campaignId = (string?)(await ReadAsync(campaign))["id"];

        // The target is a required member of the request. An empty text says that the campaign has it.
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            $$$"""{"domain_id": "{{{fixture.DomainId}}}", "target_url": "", "campaign_id": "{{{campaignId}}}", "tags": ["october"], "utm": {"utm_medium": "email"}}""",
            Ct);
        JsonObject link = await ReadAsync(created);

        Assert.True(created.StatusCode == HttpStatusCode.Created, link.ToJsonString());
        Assert.Equal("https://example.com/campaign", (string?)link["target_url"]);
        AssertSame(new JsonObject { ["title"] = "Our autumn" }, link["og"]);
        Assert.Equal("/autumn", (string?)link["deeplink_path"]);
        Assert.Equal(["ios-store", "default"], link["routing_rules"]!.AsArray().Select(rule => (string?)rule?["id"]));
        Assert.Equal(campaignId, (string?)link["campaign_id"]);
        AssertSame(new JsonObject { ["utm_source"] = "newsletter", ["utm_medium"] = "email" }, link["utm"]);
        AssertSame(new JsonArray("october", "autumn"), link["tags"]);

        // What the request says wins.
        using HttpResponseMessage own = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            $$$"""
               {
                 "domain_id": "{{{fixture.DomainId}}}", "target_url": "https://example.com/own", "campaign_id": "{{{campaignId}}}",
                 "og": {"title": "Our own"}, "deeplink_path": "/own", "utm": {"utm_source": "own"},
                 "routing_rules": [{"id": "own", "then": {"action": "web", "url": "https://example.com/own"}}]
               }
               """,
            Ct);
        link = await ReadAsync(own);
        Assert.True(own.StatusCode == HttpStatusCode.Created, link.ToJsonString());
        Assert.Equal("https://example.com/own", (string?)link["target_url"]);
        AssertSame(new JsonObject { ["title"] = "Our own" }, link["og"]);
        Assert.Equal("/own", (string?)link["deeplink_path"]);
        Assert.Equal(["own"], link["routing_rules"]!.AsArray().Select(rule => (string?)rule?["id"]));
        AssertSame(new JsonObject { ["utm_source"] = "own" }, link["utm"]);

        using HttpResponseMessage unknown = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": "https://example.com/", "campaign_id": "{{Guid.NewGuid()}}"}""",
            Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.True((await ReadAsync(unknown))["errors"]!.AsObject().ContainsKey("campaign_id"));
    }

    /// <summary>
    /// The edge node reads only the rules of a link. If the default rule stayed at the old target, each answer would show the new
    /// target, and each visitor would go to the old one. A short link has this rule for its own target too.
    /// </summary>
    /// <param name="defaultUrl">Where the default rule of the campaign goes. The target of the campaign is <c>/old</c>.</param>
    /// <param name="ofALinkWithATarget">Where the default rule goes in a new link with the target <c>/own</c>.</param>
    /// <param name="afterANewTarget">Where it goes after the campaign gets the target <c>/new</c>.</param>
    [RequiresDockerTheory]
    [InlineData("https://example.com/old", "https://example.com/own", "https://example.com/new")]
    [InlineData("https://example.com/authored", "https://example.com/authored", "https://example.com/authored")]
    public async Task ANewTarget_MovesTheDefaultRule_OnlyWhenItGoesToTheOldTarget(
        string defaultUrl, string ofALinkWithATarget, string afterANewTarget)
    {
        Fixture fixture = await SeedAsync("campaigns-target");
        using HttpClient client = fixture.Host.CreateDirectClient();
        using HttpClient visitor = StartEdge().CreateDirectClient();
        string host = (await Sql.ScalarAsync<string>(Database.DataSource, "SELECT host::text FROM domains", cancellationToken: Ct))!;
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            Campaigns,
            $$$"""
               {
                 "name": "Moves", "target_url": "https://example.com/old",
                 "routing_rules": [
                   {"id": "ios", "when": {"platform": ["ios"]}, "then": {"action": "web", "url": "https://example.com/old"}},
                   {"id": "default", "then": {"action": "web", "url": "{{{defaultUrl}}}"}}
                 ]
               }
               """,
            Ct);
        string id = (string)(await ReadAsync(created))["id"]!;

        await AssertNewLinkAsync("own", "https://example.com/own", "https://example.com/own", ofALinkWithATarget);

        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(
            client, Campaigns + "/" + id, """{"target_url": "https://example.com/new"}""", Ct);
        JsonObject campaign = await ReadAsync(changed);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("https://example.com/new", (string?)campaign["target_url"]);
        Assert.Equal(["https://example.com/old", afterANewTarget], UrlsOf(campaign));
        await AssertNewLinkAsync("copied", string.Empty, "https://example.com/new", afterANewTarget);

        // Rules in the same request stay as the client wrote them, and without a target there is nothing to follow.
        foreach (string body in new[]
        {
            """{"target_url": "https://example.com/next", "routing_rules": [{"id": "default", "then": {"action": "web", "url": "https://example.com/new"}}]}""",
            """{"target_url": null}""",
        })
        {
            using HttpResponseMessage kept = await fixture.Key.PatchRawAsync(client, Campaigns + "/" + id, body, Ct);
            Assert.Equal(["https://example.com/new"], UrlsOf(await ReadAsync(kept)));
        }

        async Task AssertNewLinkAsync(string slug, string target, string expectedTarget, string expectedDefault)
        {
            using HttpResponseMessage response = await fixture.Key.PostRawAsync(
                client,
                "/api/v1/links",
                $$"""{"domain_id": "{{fixture.DomainId}}", "slug": "{{slug}}", "target_url": "{{target}}", "campaign_id": "{{id}}"}""",
                Ct);
            JsonObject link = await ReadAsync(response);
            Assert.True(response.StatusCode == HttpStatusCode.Created, link.ToJsonString());
            Assert.Equal(expectedTarget, (string?)link["target_url"]);
            Assert.Equal(["https://example.com/old", expectedDefault], UrlsOf(link));

            using HttpRequestMessage visit = new(HttpMethod.Get, new Uri($"http://{host}/{slug}"));
            visit.Headers.UserAgent.ParseAdd(UserAgents.DesktopChrome);
            using HttpResponseMessage redirect = await visitor.SendAsync(visit, Ct);
            Assert.Equal(expectedDefault, redirect.Headers.Location?.ToString());
        }

        static IEnumerable<string?> UrlsOf(JsonObject resource) =>
            resource["routing_rules"]!.AsArray().Select(rule => (string?)rule!["then"]!["url"]);
    }

    private static void AssertSame(JsonNode expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"expected {expected.ToJsonString()}, got {actual?.ToJsonString()}");

    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();

    private async Task<Guid> InsertAsync(Guid tenantId, string name, string document) =>
        await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO campaigns (tenant_id, name, utm) VALUES ($1, $2, $3::jsonb) RETURNING id",
            [tenantId, name, document],
            Ct);

    private async Task<string> DocumentAsync(Guid id) =>
        (await Sql.ScalarAsync<string>(Database.DataSource, "SELECT utm::text FROM campaigns WHERE id = $1", [id], Ct))!;

    private async Task<Fixture> SeedAsync(string name)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost(name), cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);

        return new Fixture(host, key, tenantId, domainId);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        Guid DomainId);
}
