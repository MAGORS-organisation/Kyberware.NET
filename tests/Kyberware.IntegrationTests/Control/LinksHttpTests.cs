using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;
using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The link routes of the control plane through HTTP against a real PostgreSQL: create with a
/// custom or generated slug, read, list with filters and keyset paging,
/// update with its revision history, archive, delete, and the idempotent write.
/// </summary>
/// <remarks>
/// Every failure branch the write service can take is walked once, because each is a distinct
/// problem type a client branches on: <c>slug-invalid</c>, <c>slug-taken</c>,
/// <c>unsafe-target</c>, <c>missing-default-rule</c>, <c>invalid-routing-rules</c>,
/// <c>validation-failed</c> and the 404 that hides another tenant's domain. Targets that must pass
/// point at <c>example.com</c>, which resolves to public addresses; the safety checker refuses a
/// host that does not resolve, so a private test TLD is a failure case here, not a fixture.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed partial class LinksHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string SafeTarget = "https://example.com/landing";

    [RequiresDockerFact]
    public async Task Create_WithACustomSlug_Is201WithTheLocationAndTheLink()
    {
        Fixture fixture = await SeedAsync("links-create");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, """
                "slug": "Summer-Sale",
                "title": "Summer sale",
                "tags": ["summer", "print"],
                "utm": {"utm_source": "print"}
                """),
            Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        JsonElement link = document.RootElement;
        string id = link.GetProperty("id").GetString()!;

        Assert.Equal("/api/v1/links/" + id, response.Headers.Location?.ToString());
        Assert.Equal("summer-sale", link.GetProperty("slug").GetString());
        Assert.Equal(fixture.Host_, link.GetProperty("host").GetString());
        Assert.Equal("https://" + fixture.Host_ + "/summer-sale", link.GetProperty("short_url").GetString());
        Assert.Contains("summer-sale", link.GetProperty("qr_url").GetString(), StringComparison.Ordinal);
        Assert.Equal(SafeTarget, link.GetProperty("target_url").GetString());
        Assert.Equal("Summer sale", link.GetProperty("title").GetString());
        Assert.True(link.GetProperty("is_active").GetBoolean());
        Assert.Equal(1, link.GetProperty("version").GetInt32());
        Assert.Equal(1, link.GetProperty("routing_rules").GetArrayLength());
        Assert.Equal("print", link.GetProperty("utm").GetProperty("utm_source").GetString());
        Assert.Equal(2, link.GetProperty("tags").GetArrayLength());

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM link_versions WHERE link_id = $1",
                [long.Parse(id, CultureInfo.InvariantCulture)],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Create_WithoutASlug_GeneratesAnEightCharacterOne()
    {
        Fixture fixture = await SeedAsync("links-generated");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage first = await fixture.Key.PostRawAsync(client, "/api/v1/links", Body(fixture.DomainId), Ct);
        using HttpResponseMessage second = await fixture.Key.PostRawAsync(client, "/api/v1/links", Body(fixture.DomainId), Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        string firstSlug = await SlugOf(first);
        string secondSlug = await SlugOf(second);

        Assert.Matches(GeneratedSlug(), firstSlug);
        Assert.Matches(GeneratedSlug(), secondSlug);
        Assert.NotEqual(firstSlug, secondSlug);
    }

    [RequiresDockerFact]
    public async Task Create_WithAnEightCharacterSlug_IsCreated()
    {
        Fixture fixture = await SeedAsync("links-eight");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, "\"slug\": \"download\""),
            Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("download", await SlugOf(response));
    }

    [RequiresDockerFact]
    public async Task Create_WithoutASlug_SkipsACustomSlugWithTheSameSpelling()
    {
        // A custom slug can have the spelling of a slug that the generator has not given out yet. The
        // generator must then take its next value, and not fail or take over the other link.
        Fixture fixture = await SeedAsync("links-skip");
        using HttpClient client = fixture.Host.CreateDirectClient();
        ISlugGenerator slugs = fixture.Host.Services.GetRequiredService<ISlugGenerator>();

        // The first link makes the control plane claim a block of the counter and takes its first value.
        using HttpResponseMessage first = await fixture.Key.PostRawAsync(client, "/api/v1/links", Body(fixture.DomainId), Ct);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        long sequence = await Sql.ScalarAsync<long>(
            Database.DataSource, "SELECT max(block_start) FROM slug_sequences", cancellationToken: Ct);
        Assert.Equal(slugs.FromSequence(sequence), await SlugOf(first), ignoreCase: true);

        string next = slugs.FromSequence(sequence + 1);
        using HttpResponseMessage custom = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, "\"slug\": " + JsonSerializer.Serialize(next)),
            Ct);
        Assert.Equal(HttpStatusCode.Created, custom.StatusCode);
        Assert.Equal(next, await SlugOf(custom), ignoreCase: true);

        using HttpResponseMessage generated = await fixture.Key.PostRawAsync(client, "/api/v1/links", Body(fixture.DomainId), Ct);
        Assert.Equal(HttpStatusCode.Created, generated.StatusCode);
        Assert.Equal(slugs.FromSequence(sequence + 2), await SlugOf(generated), ignoreCase: true);
    }

    [RequiresDockerTheory]
    [InlineData("api", "reserved by the engine")]
    [InlineData("bad slug!", "characters that are not allowed")]
    [InlineData("ab", "3 to 64 characters")]
    public async Task Create_WithAnUnusableSlug_Is400SlugInvalid(string slug, string reason)
    {
        Fixture fixture = await SeedAsync("links-slug-" + slug.Length.ToString(CultureInfo.InvariantCulture));
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, "\"slug\": " + JsonSerializer.Serialize(slug)),
            Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.SlugInvalid, reason);
    }

    [RequiresDockerFact]
    public async Task Create_WithATakenSlug_Is409SlugTaken()
    {
        Fixture fixture = await SeedAsync("links-taken");
        _ = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "taken", SafeTarget, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, "\"slug\": \"TAKEN\""),
            Ct);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, ProblemCodes.SlugTaken, "already in use");
    }

    [RequiresDockerTheory]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://127.0.0.1/admin")]
    [InlineData("https://localhost/")]
    [InlineData("https://does-not-resolve.kyberware.test/")]
    public async Task Create_WithAnUnsafeTarget_Is422UnsafeTarget(string target)
    {
        Fixture fixture = await SeedAsync("links-unsafe-" + target.Length.ToString(CultureInfo.InvariantCulture));
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": {{JsonSerializer.Serialize(target)}}}"""),
            Ct);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, ProblemCodes.UnsafeTarget, null);

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM links WHERE tenant_id = $1",
                [fixture.TenantId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Create_WithRulesButNoDefaultRule_Is400MissingDefaultRule()
    {
        Fixture fixture = await SeedAsync("links-nodefault");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, """
                "routing_rules": [
                  {"id": "ios", "when": {"platform": ["ios"]}, "then": {"action": "web", "url": "https://example.com/ios"}}
                ]
                """),
            Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.MissingDefaultRule, "default rule");
    }

    [RequiresDockerFact]
    public async Task Create_WithAWebRuleThatHasNoUrl_Is400InvalidRoutingRules()
    {
        Fixture fixture = await SeedAsync("links-badrule");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, """
                "routing_rules": [
                  {"id": "default", "then": {"action": "web"}}
                ]
                """),
            Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.InvalidRoutingRules, null);
    }

    [RequiresDockerFact]
    public async Task Create_WithAConditionTheEdgeCanNeverMatch_Is400InvalidRoutingRulesOnThatValue()
    {
        // "iphone" is not a platform the edge reports and an empty "when" matches everybody. Both used
        // to be stored; the first then sent nobody to the store, the second hid every rule after it.
        Fixture fixture = await SeedAsync("links-vocabulary");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, """
                "routing_rules": [
                  {"id": "iphones", "when": {"platform": ["ios", "iphone"]}, "then": {"action": "web", "url": "https://example.com/ios"}},
                  {"id": "everyone", "when": {}, "then": {"action": "web", "url": "https://example.com/all"}},
                  {"id": "default", "then": {"action": "web", "url": "https://example.com"}}
                ]
                """),
            Ct);

        JsonElement problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.InvalidRoutingRules, null);
        JsonElement errors = problem.GetProperty("errors");

        Assert.True(errors.TryGetProperty("routing_rules[0].when.platform[1]", out JsonElement platform));
        Assert.Contains("iphone", platform[0].GetString(), StringComparison.Ordinal);
        Assert.True(errors.TryGetProperty("routing_rules[1].when", out _));
        Assert.Equal(2, errors.EnumerateObject().Count());
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links WHERE tenant_id = $1", [fixture.TenantId], Ct));
    }

    [RequiresDockerFact]
    public async Task Create_WithAnAbsoluteDeeplinkPath_IsValidationFailedOnThatField()
    {
        Fixture fixture = await SeedAsync("links-deeplink");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, "\"deeplink_path\": \"https://evil.example.com/steal\""),
            Ct);

        JsonElement problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed, null);
        Assert.True(problem.GetProperty("errors").TryGetProperty("deeplink_path", out JsonElement messages));
        Assert.Equal(1, messages.GetArrayLength());
    }

    [RequiresDockerFact]
    public async Task Create_WithExpiryBeforeActivation_IsValidationFailedOnExpiresAt()
    {
        Fixture fixture = await SeedAsync("links-window");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, """
                "starts_at": "2026-10-01T00:00:00Z",
                "expires_at": "2026-09-01T00:00:00Z"
                """),
            Ct);

        JsonElement problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed, null);
        Assert.True(problem.GetProperty("errors").TryGetProperty("expires_at", out _));
    }

    [RequiresDockerFact]
    public async Task CreateAndPatch_WithTimesThatHaveAnOffset_StoreTheSameInstantsInUtc()
    {
        // The CLI client sends a local time with the offset of its computer. PostgreSQL takes only UTC.
        Fixture fixture = await SeedAsync("links-offset");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, """
                "starts_at": "2026-12-24T18:00:00+01:00",
                "expires_at": "2026-12-31T23:59:00-05:00"
                """),
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument link = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Assert.Equal("2026-12-24T17:00:00+00:00", link.RootElement.GetProperty("starts_at").GetString());
        Assert.Equal("2027-01-01T04:59:00+00:00", link.RootElement.GetProperty("expires_at").GetString());

        string path = "/api/v1/links/" + link.RootElement.GetProperty("id").GetString();
        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(
            client,
            path,
            """{"starts_at": "2026-12-25T18:00:00+01:00", "expires_at": "2027-01-31T23:59:00-05:00"}""",
            Ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        using HttpResponseMessage read = await fixture.Key.GetAsync(client, path, Ct);
        using JsonDocument stored = JsonDocument.Parse(await read.Content.ReadAsStringAsync(Ct));
        Assert.Equal("2026-12-25T17:00:00+00:00", stored.RootElement.GetProperty("starts_at").GetString());
        Assert.Equal("2027-02-01T04:59:00+00:00", stored.RootElement.GetProperty("expires_at").GetString());
    }

    [RequiresDockerFact]
    public async Task Create_OnADomainOfAnotherTenant_IsRefusedAsOneThatDoesNotExist()
    {
        Fixture fixture = await SeedAsync("links-foreign");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "links-foreign-other", cancellationToken: Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("links-foreign-other"), cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        List<string> answers = [];

        foreach (Guid domain in new[] { otherDomain, Guid.NewGuid() })
        {
            using HttpResponseMessage response = await fixture.Key.PostRawAsync(client, "/api/v1/links", Body(domain), Ct);
            JsonObject problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ProblemCodes.ValidationFailed, (string?)problem["type"]);
            Assert.Equal("""{"domain_id":["The domain does not exist."]}""", problem["errors"]?.ToJsonString());
            _ = problem.Remove("trace_id");
            answers.Add(problem.ToJsonString());
        }

        // Any difference would tell that the domain exists.
        Assert.Equal(answers[0], answers[1]);
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links WHERE domain_id = $1", [otherDomain], Ct));
    }

    [RequiresDockerFact]
    public async Task Create_WithAViewerKey_Is403AndWithoutAKey_Is401()
    {
        Fixture fixture = await SeedAsync("links-roles");
        ControlCredentials viewer = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "viewer", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage forbidden = await viewer.PostRawAsync(client, "/api/v1/links", Body(fixture.DomainId), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using HttpResponseMessage allowedToRead = await viewer.GetAsync(client, "/api/v1/links", Ct);
        Assert.Equal(HttpStatusCode.OK, allowedToRead.StatusCode);

        // Editor is where the policy actually draws the line. Without this leg a policy raised to
        // admin or owner would pass the suite while locking out the role meant to do the writing.
        ControlCredentials editor = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "editor", Ct);
        using HttpResponseMessage written = await editor.PostRawAsync(client, "/api/v1/links", Body(fixture.DomainId), Ct);
        Assert.Equal(HttpStatusCode.Created, written.StatusCode);

        using HttpRequestMessage anonymous = new(HttpMethod.Post, new Uri("/api/v1/links", UriKind.Relative));
        anonymous.Content = new StringContent(Body(fixture.DomainId), System.Text.Encoding.UTF8, "application/json");
        using HttpResponseMessage unauthorized = await client.SendAsync(anonymous, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Get_ReturnsTheLinkWithItsHost_AndAnUnknownOrMalformedIdIs404()
    {
        Fixture fixture = await SeedAsync("links-get");
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "readme", SafeTarget, title: "Read me", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage found = await fixture.Key.GetAsync(client, LinkPath(id), Ct);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await found.Content.ReadAsStringAsync(Ct));
        Assert.Equal("readme", document.RootElement.GetProperty("slug").GetString());
        Assert.Equal("Read me", document.RootElement.GetProperty("title").GetString());
        Assert.Equal(fixture.Host_, document.RootElement.GetProperty("host").GetString());

        using HttpResponseMessage unknown = await fixture.Key.GetAsync(client, LinkPath(id + 1_000_000), Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        using HttpResponseMessage malformed = await fixture.Key.GetAsync(client, "/api/v1/links/not-a-number", Ct);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
    }

    [RequiresDockerFact]
    public async Task List_FiltersByEachParameter_AndPagesWithACursor()
    {
        Fixture fixture = await SeedAsync("links-list");
        long alpha = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "alpha-one", SafeTarget, title: "Alpha launch", cancellationToken: Ct);
        long beta = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "beta-two", SafeTarget, title: "Beta launch", cancellationToken: Ct);
        long paused = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "gamma-off", SafeTarget, isActive: false, cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET tags = ARRAY['spring', 'print'] WHERE id = $1", [alpha], Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET tags = ARRAY['spring'] WHERE id = $1", [beta], Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        Assert.Equal([alpha, beta, paused], await IdsOf(fixture.Key, client, "/api/v1/links"));
        Assert.Equal([alpha, beta], await IdsOf(fixture.Key, client, "/api/v1/links?is_active=true"));
        Assert.Equal([paused], await IdsOf(fixture.Key, client, "/api/v1/links?is_active=False"));
        Assert.Equal([beta], await IdsOf(fixture.Key, client, "/api/v1/links?search=beta"));
        Assert.Equal([alpha], await IdsOf(fixture.Key, client, "/api/v1/links?tags=spring,print"));
        Assert.Equal([alpha, beta], await IdsOf(fixture.Key, client, "/api/v1/links?tags=spring"));
        Assert.Empty(await IdsOf(fixture.Key, client, "/api/v1/links?domain_id=" + Guid.NewGuid().ToString()));
        Assert.Empty(await IdsOf(fixture.Key, client, "/api/v1/links?campaign_id=" + Guid.NewGuid().ToString()));

        // A short link of a second domain, which is also in a campaign.
        Guid domainId = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("links-list-second"), cancellationToken: Ct);
        long delta = await TestSeed.LinkAsync(Database, fixture.TenantId, domainId, "delta", SafeTarget, cancellationToken: Ct);
        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Autumn') RETURNING id", [fixture.TenantId], Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET campaign_id = $1 WHERE id = $2", [campaignId, delta], Ct);
        Assert.Equal([alpha, beta, paused], await IdsOf(fixture.Key, client, "/api/v1/links?domain_id=" + fixture.DomainId.ToString()));
        Assert.Equal([delta], await IdsOf(fixture.Key, client, "/api/v1/links?domain_id=" + domainId.ToString()));
        Assert.Equal([delta], await IdsOf(fixture.Key, client, "/api/v1/links?campaign_id=" + campaignId.ToString()));
        _ = await Sql.ExecuteAsync(Database.DataSource, "DELETE FROM links WHERE id = $1", [delta], Ct);

        // Keyset paging: one item per page, the cursor carries the reader to the next.
        using HttpResponseMessage firstPage = await fixture.Key.GetAsync(client, "/api/v1/links?limit=1", Ct);
        Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
        using JsonDocument first = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, first.RootElement.GetProperty("items").GetArrayLength());
        string? cursor = first.RootElement.GetProperty("next_cursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        IReadOnlyList<long> secondPage = await IdsOf(fixture.Key, client, "/api/v1/links?limit=1&cursor=" + Uri.EscapeDataString(cursor!));
        Assert.Single(secondPage);
        Assert.NotEqual(IdOf(first), secondPage[0]);

        // A withdrawn link is in the list only when the client asks for it.
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET quarantined_at = now() WHERE id = $1", [beta], Ct);
        Assert.Equal([alpha, paused], await IdsOf(fixture.Key, client, "/api/v1/links"));
        Assert.Equal([alpha, beta, paused], await IdsOf(fixture.Key, client, "/api/v1/links?include_quarantined=true"));
    }

    [RequiresDockerFact]
    public async Task List_WithAWrongParameter_IsRefusedByItsName()
    {
        // Before, a typing error gave the links of all domains, or the first page again, without a sign.
        Fixture fixture = await SeedAsync("links-parameters");
        using HttpClient client = fixture.Host.CreateDirectClient();

        foreach ((string query, string name) in new (string, string)[]
        {
            ("domainId=" + fixture.DomainId.ToString(), "domainId"),
            ("includeArchived=true", "includeArchived"),
            ("domain_id=all", "domain_id"),
            ("is_active=yes", "is_active"),
            ("tags=spring&tags=print", "tags"),
            ("search=a%00b", "search"),
        })
        {
            using HttpResponseMessage refused = await fixture.Key.GetAsync(client, "/api/v1/links?" + query, Ct);
            JsonElement problem = await AssertProblemAsync(refused, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed, null);
            Assert.Equal(name, Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name);
        }
    }

    [RequiresDockerFact]
    public async Task Create_WithABodyThatIsNotExact_NamesTheMember_AndKeepsTheIdempotencyKeyFree()
    {
        Fixture fixture = await SeedAsync("links-exact");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Dictionary<string, string> headers = new(StringComparer.Ordinal) { ["Idempotency-Key"] = "exact-" + Guid.NewGuid().ToString("N") };

        foreach ((string members, string name) in new (string, string)[]
        {
            ("\"domainId\": 1", "domainId"),
            ("\"slug\": \"one\", \"slug\": \"two\"", "slug"),
            ("\"starts_at\": \"2026-12-24 18:00:00\"", "starts_at"),
            ("\"tags\": \"spring\"", "tags"),
            ("""
             "routing_rules": [{"id": "all", "when": {"plattform": ["ios"]}, "then": {"action": "web", "url": "https://example.com/"}}]
             """, "routing_rules[0].when.plattform"),
        })
        {
            using HttpResponseMessage refused = await fixture.Key.SendRawAsync(
                client, HttpMethod.Post, "/api/v1/links", Body(fixture.DomainId, members), headers, Ct);
            JsonElement problem = await AssertProblemAsync(refused, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed, null);
            Assert.Equal(name, Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name);
        }

        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links", cancellationToken: Ct));

        // The client corrects its body and keeps the key.
        using HttpResponseMessage created = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/links", Body(fixture.DomainId), headers, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Create_WithATimeWithoutAnOffset_ReadsItAsUtc()
    {
        Fixture fixture = await SeedAsync("links-utc");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, "\"starts_at\": \"2026-12-24T18:00:00\", \"expires_at\": \"2027-12-24T18:00\""),
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Assert.Equal("2026-12-24T18:00:00+00:00", document.RootElement.GetProperty("starts_at").GetString());
        Assert.Equal("2027-12-24T18:00:00+00:00", document.RootElement.GetProperty("expires_at").GetString());
    }

    [RequiresDockerFact]
    public async Task Create_WithNullForTheTags_IsTheSameAsWithoutThem()
    {
        // Some typed clients send null for an empty list.
        Fixture fixture = await SeedAsync("links-null-tags");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", Body(fixture.DomainId, "\"tags\": null"), Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, document.RootElement.GetProperty("tags").GetArrayLength());
    }

    [RequiresDockerFact]
    public async Task Patch_ChangesTheFields_BumpsTheVersion_AndTheHistoryRemembersWhy()
    {
        Fixture fixture = await SeedAsync("links-patch");
        using HttpClient client = fixture.Host.CreateDirectClient();

        // Created through the API, not seeded: version 1 of the history is written by the create,
        // and the point of this test is that the history runs from creation to the edit.
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, "\"slug\": \"editable-link\""),
            Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        long id;
        using (JsonDocument creation = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)))
        {
            id = long.Parse(creation.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
            Assert.Equal(1, creation.RootElement.GetProperty("version").GetInt32());
        }

        using HttpResponseMessage patched = await fixture.Key.PatchRawAsync(
            client,
            LinkPath(id),
            """
            {
              "title": "Edited",
              "tags": ["edited"],
              "expires_at": "2030-01-01T00:00:00Z",
              "expired_url": "https://example.com/expired",
              "change_note": "extended into 2030"
            }
            """,
            Ct);

        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await patched.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Edited", document.RootElement.GetProperty("title").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("https://example.com/expired", document.RootElement.GetProperty("expired_url").GetString());
        Assert.Equal(SafeTarget, document.RootElement.GetProperty("target_url").GetString());

        using HttpResponseMessage history = await fixture.Key.GetAsync(client, LinkPath(id) + "/versions", Ct);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using JsonDocument versions = JsonDocument.Parse(await history.Content.ReadAsStringAsync(Ct));
        JsonElement items = versions.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal(2, items[0].GetProperty("version").GetInt32());
        Assert.Equal("extended into 2030", items[0].GetProperty("change_note").GetString());
        Assert.Equal("Edited", items[0].GetProperty("snapshot").GetProperty("title").GetString());
        Assert.Equal(1, items[1].GetProperty("version").GetInt32());
    }

    [RequiresDockerFact]
    public async Task Versions_HaveTheMembersOfTheLink_AndTheNewestOneIsTheLink()
    {
        Fixture fixture = await SeedAsync("links-versions");
        using HttpClient client = fixture.Host.CreateDirectClient();
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(fixture.DomainId, """
                "title": "First",
                "tags": ["print"],
                "utm": {"utm_source": "print"},
                "og": {"title": "Card"},
                "expires_at": "2030-01-01T00:00:00Z",
                "routing_rules": [
                  {"id": "ios", "when": {"platform": ["ios"]}, "then": {"action": "store_only", "store_url": "https://example.com/store"}},
                  {"id": "default", "then": {"action": "web", "url": "https://example.com/landing"}}
                ]
                """),
            Ct);
        JsonNode first = await ReadAsync(created);
        string path = "/api/v1/links/" + (string?)first["id"];
        using HttpResponseMessage patched = await fixture.Key.PatchRawAsync(client, path, """{"title": "Second"}""", Ct);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);

        using HttpResponseMessage link = await fixture.Key.GetAsync(client, path, Ct);
        using HttpResponseMessage history = await fixture.Key.GetAsync(client, path + "/versions", Ct);

        JsonNode now = await ReadAsync(link);
        JsonArray versions = (await ReadAsync(history))["items"]!.AsArray();
        Assert.Equal(2, versions.Count);
        Assert.Equal(now.ToJsonString(), versions[0]?["snapshot"]?.ToJsonString());

        // The first version is the answer to the request that made it. The database stores fewer digits of a time.
        Assert.Equal((string?)first["created_at"], (string?)first["updated_at"]);
        first["created_at"] = now["created_at"]!.DeepClone();
        first["updated_at"] = now["created_at"]!.DeepClone();
        Assert.Equal(first.ToJsonString(), versions[1]?["snapshot"]?.ToJsonString());
    }

    [RequiresDockerFact]
    public async Task Versions_OfAnEarlierRelease_HaveTheFormOfTheApi_SoAClientCanSendTheirValuesBack()
    {
        // Until 1.0.0-a3, the answer was the row of the database: texts that hold JSON, and names such as AppOrStore,
        // which the API refuses.
        const string storedRules =
            """[{"id": "ios", "when": {"platform": ["ios"], "time_window": {"from": "2026-01-01T00:00:00+00:00"}}, "then": {"action": "AppOrStore", "store_url": "https://example.com/store", "interstitial": "Never"}}, {"id": "default", "then": {"action": "Web", "url": "https://example.com/before", "interstitial": "Auto"}}]""";
        const string rules =
            """[{"id":"ios","when":{"platform":["ios"],"time_window":{"from":"2026-01-01T00:00:00+00:00"}},"then":{"action":"app_or_store","store_url":"https://example.com/store","interstitial":"never"}},{"id":"default","then":{"action":"web","url":"https://example.com/before","interstitial":"auto"}}]""";
        Fixture fixture = await SeedAsync("links-old-versions");
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "restored", SafeTarget, cancellationToken: Ct);
        JsonObject stored = new()
        {
            ["id"] = id,
            ["tenant_id"] = fixture.TenantId.ToString(),
            ["domain_id"] = fixture.DomainId.ToString(),
            ["slug"] = "restored",
            ["target_url"] = "https://example.com/before",
            ["routing_rules"] = storedRules,
            ["og_meta"] = "{}",
            ["utm"] = """{"utm_source": null, "utm_medium": "email"}""",
            ["tags"] = new JsonArray((JsonNode?)"before"),
            ["is_active"] = true,
            ["created_at"] = "0001-01-01T00:00:00+00:00",
            ["updated_at"] = "0001-01-01T00:00:00+00:00",
            ["version"] = 1,
        };
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "WITH newer AS (UPDATE links SET version = 2 WHERE id = $1) INSERT INTO link_versions (link_id, version, snapshot) VALUES ($1, 1, $2::jsonb)",
            [id, stored.ToJsonString()],
            Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage history = await fixture.Key.GetAsync(client, LinkPath(id) + "/versions", Ct);
        using JsonDocument page = JsonDocument.Parse(await history.Content.ReadAsStringAsync(Ct));
        JsonElement version = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
        JsonElement snapshot = version.GetProperty("snapshot");

        Assert.Equal(id.ToString(CultureInfo.InvariantCulture), snapshot.GetProperty("id").GetString());
        Assert.Equal("https://" + fixture.Host_ + "/restored", snapshot.GetProperty("short_url").GetString());
        Assert.Equal(rules, snapshot.GetProperty("routing_rules").GetRawText());
        Assert.Equal("""{"utm_medium":"email"}""", snapshot.GetProperty("utm").GetRawText());
        Assert.Equal(version.GetProperty("changed_at").GetString(), snapshot.GetProperty("updated_at").GetString());
        Assert.StartsWith("20", snapshot.GetProperty("created_at").GetString(), StringComparison.Ordinal);

        string[] members = ["target_url", "routing_rules", "og", "utm", "tags"];
        string change = string.Join(", ", members.Select(member => $"\"{member}\": {snapshot.GetProperty(member).GetRawText()}"));
        using HttpResponseMessage restored = await fixture.Key.PatchRawAsync(client, LinkPath(id), "{" + change + "}", Ct);
        string answer = await restored.Content.ReadAsStringAsync(Ct);

        Assert.True(restored.StatusCode == HttpStatusCode.OK, answer);
        using JsonDocument link = JsonDocument.Parse(answer);
        Assert.All(
            members,
            member => Assert.Equal(snapshot.GetProperty(member).GetRawText(), link.RootElement.GetProperty(member).GetRawText()));
    }

    /// <summary>
    /// A short link can have its target only in its rules. Then no answer has <c>target_url</c>, and a client can send the values
    /// of a version back.
    /// </summary>
    [RequiresDockerFact]
    public async Task ALinkWithATargetOnlyInItsRules_HasNoTargetUrl_AndItsValuesCanBeSentBack()
    {
        Fixture fixture = await SeedAsync("links-rules-only");
        using HttpClient client = fixture.Host.CreateDirectClient();
        const string rules =
            """[{"id":"ios","when":{"platform":["ios"]},"then":{"action":"block","interstitial":"auto"}},{"id":"default","then":{"action":"web","url":"https://example.com/one","interstitial":"auto"}}]""";
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": "", "routing_rules": {{rules}}, "tags": ["one"]}""", Ct);
        JsonNode link = await ReadAsync(created);
        Assert.True(created.StatusCode == HttpStatusCode.Created, link.ToJsonString());
        string path = "/api/v1/links/" + (string?)link["id"];

        // An empty text says the same as before, so it changes nothing.
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync("""{"target_url": "", "tags": ["two"]}""")).Status);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync("""{"target_url": "https://example.com/two", "routing_rules": null}""")).Status);

        using HttpResponseMessage found = await fixture.Key.GetAsync(client, path, Ct);
        using HttpResponseMessage history = await fixture.Key.GetAsync(client, path + "/versions", Ct);
        JsonArray versions = (await ReadAsync(history))["items"]!.AsArray();
        JsonObject snapshot = versions[1]!["snapshot"]!.AsObject();
        Assert.Equal("https://example.com/two", (string?)(await ReadAsync(found))["target_url"]);
        Assert.Equal(["two"], snapshot["tags"]!.AsArray().Select(tag => (string?)tag));
        Assert.All(new[] { link.AsObject(), snapshot }, answer => Assert.False(answer.ContainsKey("target_url")));

        // Without rules of its own, a short link needs its target.
        foreach (string body in new[]
        {
            """{"target_url": ""}""",
            """{"target_url": "", "routing_rules": []}""",
            """{"target_url": "", "routing_rules": [{"id": "default", "then": {"action": "block"}}]}""",
        })
        {
            (HttpStatusCode status, JsonNode problem) = await PatchAsync(body);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal(["target_url"], problem["errors"]!.AsObject().Select(error => error.Key));
        }

        // The rule of a new short link: the rules of the request have a target. This is version 2 again.
        JsonObject back = new() { ["target_url"] = string.Empty };

        foreach (string member in new[] { "routing_rules", "og", "utm", "tags", "is_active" })
        {
            back[member] = snapshot[member]?.DeepClone();
        }

        (HttpStatusCode restored, JsonNode answer) = await PatchAsync(back.ToJsonString());
        Assert.True(restored == HttpStatusCode.OK, answer.ToJsonString());
        Assert.False(answer.AsObject().ContainsKey("target_url"));
        Assert.Equal(rules, answer["routing_rules"]?.ToJsonString());

        // Now there is no target for a default rule.
        (HttpStatusCode refused, JsonNode missing) = await PatchAsync("""{"routing_rules": null}""");
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Equal(["target_url"], missing["errors"]!.AsObject().Select(error => error.Key));

        async Task<(HttpStatusCode Status, JsonNode Body)> PatchAsync(string body)
        {
            using HttpResponseMessage response = await fixture.Key.PatchRawAsync(client, path, body, Ct);

            return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!);
        }
    }

    [RequiresDockerFact]
    public async Task Versions_ThatNobodyCanRead_StayInTheList_WithoutASnapshot()
    {
        Fixture fixture = await SeedAsync("links-broken-version");
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "broken", SafeTarget, cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO link_versions (link_id, version, change_note) VALUES ($1, 1, 'by a script')",
            [id],
            Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage history = await fixture.Key.GetAsync(client, LinkPath(id) + "/versions", Ct);

        JsonObject version = Assert.Single((await ReadAsync(history))["items"]!.AsArray())!.AsObject();
        Assert.Equal("by a script", (string?)version["change_note"]);
        Assert.False(version.ContainsKey("snapshot"));
    }

    /// <summary>
    /// A client can send the values of a snapshot back. With an empty value in place of one that cannot be read, it would remove
    /// all rules, for example the one that blocks a country.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("routing_rules", """[{"id": "blocked", "when": {"country": ["US"]}, "then": {"action": "Teleport"}}, {"id": "default", "then": {"action": "Block"}}]""")]
    [InlineData("routing_rules", """[{"id": "blocked", "when": {"country": ["US"], "time_window": {"time_zone": "Europe/Bratislava"}}, "then": {"action": "Block"}}, {"id": "default", "then": {"action": "Block"}}]""")]
    [InlineData("utm", """{"utm_source": 7}""")]
    [InlineData("og_meta", "[]")]
    [InlineData("og_meta", """{"title": "Sale", "video_url": "https://example.com/video"}""")]
    public async Task AChange_KeepsAValueThatNobodyCanRead_AndNoVersionShowsItAsEmpty(string column, string stored)
    {
        Fixture fixture = await SeedAsync("links-unreadable");
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "future", SafeTarget, cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, $"UPDATE links SET {column} = $1::jsonb", [stored], Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, LinkPath(id), """{"title": "Changed"}""", Ct);
        using HttpResponseMessage history = await fixture.Key.GetAsync(client, LinkPath(id) + "/versions", Ct);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        string? kept = await Sql.ScalarAsync<string>(Database.DataSource, $"SELECT {column}::text FROM links", cancellationToken: Ct);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(stored), JsonNode.Parse(kept!)), kept);
        JsonObject version = Assert.Single((await ReadAsync(history))["items"]!.AsArray())!.AsObject();
        Assert.Equal(2, (int?)version["version"]);
        Assert.False(version.ContainsKey("snapshot"));

        // What the request names is replaced.
        using HttpResponseMessage replaced = await fixture.Key.PatchRawAsync(
            client, LinkPath(id), """{"routing_rules": null, "utm": null, "og": null}""", Ct);
        using HttpResponseMessage newer = await fixture.Key.GetAsync(client, LinkPath(id) + "/versions?limit=1", Ct);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal("Changed", (string?)(await ReadAsync(newer))["items"]?[0]?["snapshot"]?["title"]);
    }

    /// <summary>
    /// The default rule follows the target. In rules that cannot be read, it would keep the old one. The short link would then go
    /// to the old target as soon as a release that can read the rules runs again.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("""{"country": ["US"]}""", "Teleport")]
    [InlineData("""{"country": ["US"], "time_window": {"time_zone": "Europe/Bratislava"}}""", "Block")]
    public async Task ANewTarget_WithStoredRulesThatNobodyCanRead_NeedsRulesToo(string when, string action)
    {
        Fixture fixture = await SeedAsync("links-unreadable-target");
        string stored =
            $$$"""[{"id": "first", "when": {{{when}}}, "then": {"action": "{{{action}}}"}}, {"id": "default", "then": {"action": "Web", "url": "{{{SafeTarget}}}"}}]""";
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "future", SafeTarget, stored, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage same = await fixture.Key.PatchRawAsync(
            client, LinkPath(id), $$"""{"target_url": "{{SafeTarget}}", "title": "The same target"}""", Ct);
        using HttpResponseMessage refused = await fixture.Key.PatchRawAsync(
            client, LinkPath(id), """{"target_url": "https://example.com/moved"}""", Ct);
        string? kept = await Sql.ScalarAsync<string>(
            Database.DataSource, "SELECT jsonb_build_array(target_url, routing_rules)::text FROM links", cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        JsonNode problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(["routing_rules"], problem["errors"]!.AsObject().Select(error => error.Key));
        Assert.True(JsonNode.DeepEquals(new JsonArray(SafeTarget, JsonNode.Parse(stored)), JsonNode.Parse(kept!)), kept);

        using HttpResponseMessage moved = await fixture.Key.PatchRawAsync(
            client, LinkPath(id), """{"target_url": "https://example.com/moved", "routing_rules": null}""", Ct);
        JsonNode answer = await ReadAsync(moved);
        Assert.Equal("https://example.com/moved", (string?)answer["target_url"]);
        Assert.Equal("https://example.com/moved", (string?)Assert.Single(answer["routing_rules"]!.AsArray())!["then"]!["url"]);
    }

    /// <summary>
    /// A later release can store a condition that this one does not know. Each answer has it. A client that sends the rules back
    /// learns from the error that this release cannot store it, so nobody removes a condition without a sign.
    /// </summary>
    [RequiresDockerFact]
    public async Task AConditionOfALaterRelease_IsInEachAnswer_AndCannotBeSentBack()
    {
        const string rule = """{"id":"later","when":{"country":["US"],"weather":["rain"]},"then":{"action":"block","interstitial":"auto"}}""";
        const string rules = $$$"""[{{{rule}}},{"id":"default","then":{"action":"web","url":"{{{SafeTarget}}}","interstitial":"auto"}}]""";
        Fixture fixture = await SeedAsync("links-later-condition");
        string stored = rules.Replace("\"block\"", "\"Block\"", StringComparison.Ordinal)
            .Replace("\"web\"", "\"Web\"", StringComparison.Ordinal)
            .Replace("\"auto\"", "\"Auto\"", StringComparison.Ordinal);
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "later", SafeTarget, stored, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(client, LinkPath(id), """{"title": "Changed"}""", Ct);
        using HttpResponseMessage found = await fixture.Key.GetAsync(client, LinkPath(id), Ct);
        using HttpResponseMessage history = await fixture.Key.GetAsync(client, LinkPath(id) + "/versions", Ct);

        AssertRules(rules, await ReadAsync(changed));
        AssertRules(rules, await ReadAsync(found));
        AssertRules(rules, (await ReadAsync(history))["items"]?[0]?["snapshot"]);

        using HttpResponseMessage back = await fixture.Key.PatchRawAsync(client, LinkPath(id), $$"""{"routing_rules": {{rules}}}""", Ct);
        JsonNode problem = JsonNode.Parse(await back.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(HttpStatusCode.BadRequest, back.StatusCode);
        Assert.Equal(ProblemCodes.ValidationFailed, (string?)problem["type"]);
        Assert.Equal(["routing_rules[0].when.weather"], problem["errors"]!.AsObject().Select(error => error.Key));
        string? kept = await Sql.ScalarAsync<string>(Database.DataSource, "SELECT routing_rules::text FROM links", cancellationToken: Ct);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(stored), JsonNode.Parse(kept!)), kept);

        // The default rule follows a new target, and the other rule keeps its condition.
        using HttpResponseMessage moved = await fixture.Key.PatchRawAsync(
            client, LinkPath(id), """{"target_url": "https://example.com/moved"}""", Ct);
        AssertRules(rules.Replace(SafeTarget, "https://example.com/moved", StringComparison.Ordinal), await ReadAsync(moved));

        // The control plane says what the edge node of this release does with the rule.
        using HttpResponseMessage simulated = await fixture.Key.PostRawAsync(client, LinkPath(id) + "/simulate", """{"country": "US"}""", Ct);
        JsonNode simulation = await ReadAsync(simulated);
        Assert.Equal("blocked", (string?)simulation["decision"]);
        Assert.Contains("weather", (string?)simulation["trace"]?[0]?["detail"], StringComparison.Ordinal);

        static void AssertRules(string expected, JsonNode? link) =>
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), link?["routing_rules"]), link?.ToJsonString());
    }

    [RequiresDockerFact]
    public async Task Patch_OfTheTargetAlone_MovesTheRuleThatWasFollowingIt()
    {
        // The edge routes from the rule set alone; target_url is not read at resolve time. A link
        // created without rules is stored with a catch-all synthesised from its target, so a patch
        // of the target that left that rule behind would send every visitor to the old page while
        // the API, the history and the console all showed the new one.
        Fixture fixture = await SeedAsync("links-retarget");
        using HttpClient client = fixture.Host.CreateDirectClient();
        long id;

        using (HttpResponseMessage created = await fixture.Key.PostRawAsync(client, "/api/v1/links", Body(fixture.DomainId), Ct))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
            id = long.Parse(document.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
            JsonElement rule = Assert.Single(document.RootElement.GetProperty("routing_rules").EnumerateArray());
            Assert.Equal(SafeTarget, rule.GetProperty("then").GetProperty("url").GetString());
        }

        using HttpResponseMessage patched = await fixture.Key.PatchRawAsync(
            client,
            LinkPath(id),
            """{"target_url": "https://example.com/moved"}""",
            Ct);

        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        using JsonDocument answer = JsonDocument.Parse(await patched.Content.ReadAsStringAsync(Ct));
        Assert.Equal("https://example.com/moved", answer.RootElement.GetProperty("target_url").GetString());
        JsonElement moved = Assert.Single(answer.RootElement.GetProperty("routing_rules").EnumerateArray());
        Assert.Equal("https://example.com/moved", moved.GetProperty("then").GetProperty("url").GetString());

        // What the edge will read, not only what the API answered.
        Assert.Contains(
            "https://example.com/moved",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT routing_rules::text FROM links WHERE id = $1", [id], Ct),
            StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Patch_OfTheTargetAlone_LeavesAnAuthoredRuleSetAsWritten()
    {
        // The other half of the contract: where the caller wrote a rule set of their own, the two
        // fields are meant to be able to differ, and a target change must not rewrite their rules.
        Fixture fixture = await SeedAsync("links-authored-rules");
        using HttpClient client = fixture.Host.CreateDirectClient();
        long id;

        using (HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/links",
            Body(
                fixture.DomainId,
                """
                "routing_rules": [
                  {"id": "everyone", "then": {"action": "web", "url": "https://example.com/authored"}}
                ]
                """),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
            id = long.Parse(document.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        }

        using HttpResponseMessage patched = await fixture.Key.PatchRawAsync(
            client,
            LinkPath(id),
            """{"target_url": "https://example.com/elsewhere"}""",
            Ct);

        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        using JsonDocument answer = JsonDocument.Parse(await patched.Content.ReadAsStringAsync(Ct));
        Assert.Equal("https://example.com/elsewhere", answer.RootElement.GetProperty("target_url").GetString());
        JsonElement rule = Assert.Single(answer.RootElement.GetProperty("routing_rules").EnumerateArray());
        Assert.Equal("https://example.com/authored", rule.GetProperty("then").GetProperty("url").GetString());
    }

    [RequiresDockerFact]
    public async Task Patch_WithAnUnsafeTarget_Is422AndLeavesTheLinkAlone()
    {
        Fixture fixture = await SeedAsync("links-patch-unsafe");
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "steady", SafeTarget, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PatchRawAsync(
            client,
            LinkPath(id),
            """{"target_url": "http://169.254.169.254/latest/meta-data/"}""",
            Ct);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, ProblemCodes.UnsafeTarget, null);
        Assert.Equal(
            SafeTarget,
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT target_url FROM links WHERE id = $1", [id], Ct));
        Assert.Equal(
            1,
            await Sql.ScalarAsync<int>(Database.DataSource, "SELECT version FROM links WHERE id = $1", [id], Ct));
    }

    [RequiresDockerFact]
    public async Task Patch_UnknownLink_Is404_AndAnotherTenantsLink_IsTheSame404()
    {
        Fixture fixture = await SeedAsync("links-patch-404");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "links-patch-404-other", cancellationToken: Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("links-patch-404-other"), cancellationToken: Ct);
        long theirs = await TestSeed.LinkAsync(Database, otherTenant, otherDomain, "theirs", SafeTarget, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage unknown = await fixture.Key.PatchRawAsync(client, LinkPath(theirs + 1_000_000), """{"title": "x"}""", Ct);
        using HttpResponseMessage foreign = await fixture.Key.PatchRawAsync(client, LinkPath(theirs), """{"title": "x"}""", Ct);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Null(await Sql.ScalarAsync<string>(Database.DataSource, "SELECT title FROM links WHERE id = $1", [theirs], Ct));
    }

    [RequiresDockerFact]
    public async Task Archive_DeactivatesTheLinkAndRecordsARevision()
    {
        Fixture fixture = await SeedAsync("links-archive");
        long id = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "retired", SafeTarget, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage archived = await fixture.Key.SendRawAsync(client, HttpMethod.Post, LinkPath(id) + "/archive", null, null, Ct);

        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await archived.Content.ReadAsStringAsync(Ct));
        Assert.False(document.RootElement.GetProperty("is_active").GetBoolean());
        Assert.Equal(2, document.RootElement.GetProperty("version").GetInt32());

        Assert.False(await Sql.ScalarAsync<bool>(Database.DataSource, "SELECT is_active FROM links WHERE id = $1", [id], Ct));
        Assert.Equal(
            "Archived through the control plane.",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT change_note FROM link_versions WHERE link_id = $1 ORDER BY version DESC LIMIT 1",
                [id],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Delete_Is204_AndTheLinkAndItsHistoryAreGone()
    {
        Fixture fixture = await SeedAsync("links-delete");
        using HttpClient client = fixture.Host.CreateDirectClient();

        // Created and edited through the API, so that there is a history to be gone: a seeded row
        // has no revisions, and asserting that none survive it would prove nothing.
        long id;

        using (HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/links", Body(fixture.DomainId, "\"slug\": \"doomed\""), Ct))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
            id = long.Parse(document.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        }

        using (HttpResponseMessage edited = await fixture.Key.PatchRawAsync(
            client, LinkPath(id), """{"title": "Doomed"}""", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        }

        Assert.Equal(
            2L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM link_versions WHERE link_id = $1", [id], Ct));

        using HttpResponseMessage deleted = await fixture.Key.DeleteAsync(client, LinkPath(id), Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using HttpResponseMessage gone = await fixture.Key.GetAsync(client, LinkPath(id), Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        using HttpResponseMessage again = await fixture.Key.DeleteAsync(client, LinkPath(id), Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);

        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links WHERE id = $1", [id], Ct));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM link_versions WHERE link_id = $1", [id], Ct));
    }

    [RequiresDockerFact]
    public async Task Delete_AReportedLink_Is409UntilEveryReportIsClosed()
    {
        // Deleting a link deletes its reports with it, so the owner of a phishing link must not be able to
        // make the notice against it disappear.
        Fixture fixture = await SeedAsync("links-delete-reported");
        using HttpClient client = fixture.Host.CreateDirectClient();
        long id = await TestSeed.LinkAsync(
            Database, fixture.TenantId, fixture.DomainId, "reported", "https://example.com/", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason, status) VALUES ($1, $2, 'spam', 'resolved'), ($1, $2, 'phishing', 'new')",
            [id, fixture.TenantId],
            Ct);

        foreach (string undecided in new[] { "new", "triaged", "confirmed" })
        {
            _ = await Sql.ExecuteAsync(
                Database.DataSource, "UPDATE abuse_reports SET status = $1 WHERE reason = 'phishing'", [undecided], Ct);
            using HttpResponseMessage refused = await fixture.Key.DeleteAsync(client, LinkPath(id), Ct);
            await AssertProblemAsync(refused, HttpStatusCode.Conflict, ProblemCodes.WriteConflict, "until the report is closed");
        }

        Assert.Equal(2L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM abuse_reports", cancellationToken: Ct));
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log WHERE action = 'link.deleted'", cancellationToken: Ct));

        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE abuse_reports SET status = 'rejected' WHERE reason = 'phishing'", cancellationToken: Ct);
        using HttpResponseMessage deleted = await fixture.Key.DeleteAsync(client, LinkPath(id), Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Create_WithTheSameIdempotencyKeyAndBody_ReplaysTheFirstAnswer()
    {
        Fixture fixture = await SeedAsync("links-idem");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Dictionary<string, string> headers = new(StringComparer.Ordinal) { ["Idempotency-Key"] = "retry-" + Guid.NewGuid().ToString("N") };
        string body = Body(fixture.DomainId, "\"slug\": \"once-only\"");

        using HttpResponseMessage first = await fixture.Key.SendRawAsync(client, HttpMethod.Post, "/api/v1/links", body, headers, Ct);
        using HttpResponseMessage replay = await fixture.Key.SendRawAsync(client, HttpMethod.Post, "/api/v1/links", body, headers, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await replay.Content.ReadAsStringAsync(Ct));

        // One link, not two: the second request never reached the handler.
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links WHERE tenant_id = $1", [fixture.TenantId], Ct));
    }

    [RequiresDockerFact]
    public async Task Create_WithTheSameIdempotencyKeyAndADifferentBody_Is409IdempotencyConflict()
    {
        Fixture fixture = await SeedAsync("links-idem-conflict");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Dictionary<string, string> headers = new(StringComparer.Ordinal) { ["Idempotency-Key"] = "reused-" + Guid.NewGuid().ToString("N") };

        using HttpResponseMessage first = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/links", Body(fixture.DomainId, "\"slug\": \"first-body\""), headers, Ct);
        using HttpResponseMessage conflict = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/links", Body(fixture.DomainId, "\"slug\": \"second-body\""), headers, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, ProblemCodes.IdempotencyConflict, null);

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links WHERE tenant_id = $1", [fixture.TenantId], Ct));
    }

    /// <summary>
    /// The control plane holds an answer in memory, and it stores the answer for the key. All tenants share both. With an error for
    /// each wrong value, a request with 1 MB had an answer with 57 MB.
    /// </summary>
    [RequiresDockerFact]
    public async Task ARefusalOfManyWrongValues_IsShort_AndSoIsTheStoredAnswer()
    {
        const int most = 20_000;
        Fixture fixture = await SeedAsync("links-many-errors");
        using HttpClient client = fixture.Host.CreateDirectClient();
        string texts = string.Join(',', Enumerable.Repeat("\"a\"", 200_000));
        string nulls = string.Join(',', Enumerable.Repeat("null", 100_000));
        string unknown = string.Join(',', Enumerable.Range(1, 20_000).Select(static _ => $"\"{Guid.NewGuid()}\""));
        string rules = $$$"""[{"id": "a", "when": {"channel": [{{{texts}}}]}, "then": {"action": "block"}}, {"id": "b", "then": {"action": "block"}}]""";

        foreach ((string resource, string body, string type) in ((string, string, string)[])
                 [
                     ("links", Body(fixture.DomainId, "\"routing_rules\": " + rules), ProblemCodes.InvalidRoutingRules),
                     ("campaigns", $$"""{"name": "Many", "routing_rules": [{{nulls}}], "tags": [{{nulls}}]}""", ProblemCodes.ValidationFailed),
                     ("apps", $$"""{"platform": "android", "bundle_id": "com.example.app", "domain_ids": [{{unknown}}]}""", ProblemCodes.ValidationFailed),
                 ])
        {
            Dictionary<string, string> headers = new(StringComparer.Ordinal) { ["Idempotency-Key"] = "many-" + resource };
            using HttpResponseMessage refused = await fixture.Key.SendRawAsync(client, HttpMethod.Post, "/api/v1/" + resource, body, headers, Ct);

            _ = await AssertProblemAsync(refused, HttpStatusCode.BadRequest, type, detailFragment: null);
            Assert.InRange((await refused.Content.ReadAsStringAsync(Ct)).Length, 1, most);
        }

        Assert.Equal(
            3L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM idempotency_records WHERE length(response_body) <= $1", [most], Ct));
    }

    [RequiresDockerFact]
    public async Task ARefusalThatIsReplayed_IsStillAProblemDocument()
    {
        Fixture fixture = await SeedAsync("links-idem-refusal");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Dictionary<string, string> headers = new(StringComparer.Ordinal) { ["Idempotency-Key"] = "refused-" + Guid.NewGuid().ToString("N") };

        using HttpResponseMessage first = await fixture.Key.SendRawAsync(
            client, HttpMethod.Patch, LinkPath(1), """{"title": "Nobody's"}""", headers, Ct);
        using HttpResponseMessage replay = await fixture.Key.SendRawAsync(
            client, HttpMethod.Patch, LinkPath(1), """{"title": "Nobody's"}""", headers, Ct);

        await AssertProblemAsync(first, HttpStatusCode.NotFound, ProblemCodes.NotFound, "no link");
        await AssertProblemAsync(replay, HttpStatusCode.NotFound, ProblemCodes.NotFound, "no link");
        Assert.Equal(["true"], replay.Headers.GetValues("Idempotency-Replayed"));
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await replay.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A generated slug: eight characters of the base62 alphabet, nothing else.</summary>
    [GeneratedRegex("^[0-9A-Za-z]{8}$")]
    private static partial Regex GeneratedSlug();

    private static string LinkPath(long id) =>
        string.Create(CultureInfo.InvariantCulture, $"/api/v1/links/{id}");

    /// <summary>A create body for the fixture's domain and the safe target, plus any extra members.</summary>
    private static string Body(Guid domainId, string? extraMembers = null)
    {
        string extra = string.IsNullOrWhiteSpace(extraMembers) ? string.Empty : ", " + extraMembers;
        return string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"domain_id": "{{domainId}}", "target_url": "{{SafeTarget}}"{{extra}}}""");
    }

    /// <summary>The body of an answer without an error.</summary>
    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, body);

        return JsonNode.Parse(body)!;
    }

    private static async Task<string> SlugOf(HttpResponseMessage response)
    {
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return document.RootElement.GetProperty("slug").GetString()!;
    }

    private static long IdOf(JsonDocument page) =>
        long.Parse(page.RootElement.GetProperty("items")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

    private static async Task<IReadOnlyList<long>> IdsOf(ControlCredentials key, HttpClient client, string path)
    {
        using HttpResponseMessage response = await key.GetAsync(client, path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        List<long> ids = [];
        foreach (JsonElement item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            ids.Add(long.Parse(item.GetProperty("id").GetString()!, CultureInfo.InvariantCulture));
        }

        // The list is newest first; the seed order is what the assertions are written in.
        ids.Sort();
        return ids;
    }

    /// <summary>Asserts a problem document and returns it for further inspection.</summary>
    private static async Task<JsonElement> AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string type,
        string? detailFragment)
    {
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(
            response.StatusCode == status,
            string.Create(CultureInfo.InvariantCulture, $"expected {(int)status}, got {(int)response.StatusCode}: {body}"));
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement problem = document.RootElement.Clone();
        Assert.Equal(type, problem.GetProperty("type").GetString());

        if (detailFragment is not null)
        {
            Assert.Contains(detailFragment, problem.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        return problem;
    }

    private async Task<Fixture> SeedAsync(string name)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);
        return new Fixture(controlHost, key, tenantId, domainId, host);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        Guid DomainId,
        string Host_);
}
