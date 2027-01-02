using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kyberware.Analytics.Postgres;
using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Domains;
using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The domain routes of the control plane through HTTP against a real PostgreSQL: registering a
/// host with its normalisation, the consent-mode override that may only
/// tighten the tenant's mode, the one-host-one-tenant rule, the refusal to delete a host that still
/// serves links, and verification runs that record what DNS and the association files answered.
/// </summary>
/// <remarks>
/// Verification reaches out to the host it verifies. A host under the private test TLD does not
/// resolve, which is the failure every check has to report cleanly; <c>example.com</c> resolves
/// and answers 404 for the association files, which is the "reachable but not set up" shape an
/// operator sees before publishing the files.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class DomainsHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private readonly PublishedTxtRecords _dns = new();

    [RequiresDockerFact]
    public async Task Create_NormalisesTheHost_AndAnswers201WithAPendingDomain()
    {
        Fixture fixture = await SeedAsync("domains-create");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/domains",
            """{"host": "WWW.Links.Example.COM.", "is_default": true}""",
            Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        JsonElement domain = document.RootElement;
        Guid id = domain.GetProperty("id").GetGuid();

        Assert.Equal("/api/v1/domains/" + id.ToString(), response.Headers.Location?.ToString());
        Assert.Equal("links.example.com", domain.GetProperty("host").GetString());
        Assert.True(domain.GetProperty("is_default").GetBoolean());
        Assert.True(domain.GetProperty("is_active").GetBoolean());
        Assert.Equal("pending", domain.GetProperty("aasa_status").GetString());
        Assert.Equal("pending", domain.GetProperty("assetlinks_status").GetString());
        Assert.Equal(fixture.TenantId, domain.GetProperty("tenant_id").GetGuid());
        Assert.False(
            domain.TryGetProperty("consent_mode_override", out JsonElement consentOverride)
            && consentOverride.ValueKind != JsonValueKind.Null,
            "a domain inherits the tenant consent mode unless one is set");

        Assert.Equal(
            "links.example.com",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT host FROM domains WHERE id = $1", [id], Ct));
    }

    [RequiresDockerFact]
    public async Task Create_WithAnInternationalisedHost_StoresThePunycodeForm()
    {
        Fixture fixture = await SeedAsync("domains-idn");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/domains",
            """{"host": "odkazy.zákazník.example"}""",
            Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        string host = document.RootElement.GetProperty("host").GetString()!;
        Assert.StartsWith("odkazy.xn--", host, StringComparison.Ordinal);
        Assert.EndsWith(".example", host, StringComparison.Ordinal);
    }

    [RequiresDockerTheory]
    [InlineData("""{"host": "not a host"}""", "host")]
    [InlineData("""{"host": ""}""", "host")]
    [InlineData("""{"host": "links.example.com", "consent_mode_override": "loose"}""", "consent_mode_override")]
    [InlineData("""{"host": "links.example.com", "consent_mode_override": "full"}""", "consent_mode_override")]
    public async Task Create_WithAnUnusableDescription_IsValidationFailedOnTheField(string body, string field)
    {
        // The tenant runs in aggregate_only; "full" would widen it, which an override may never do.
        Fixture fixture = await SeedAsync("domains-invalid-" + field);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(client, "/api/v1/domains", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), "no error recorded for " + field);
    }

    [RequiresDockerFact]
    public async Task Create_WithATighterConsentOverride_StoresIt()
    {
        Fixture fixture = await SeedAsync("domains-consent");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/domains",
            """{"host": "quiet.example.com", "consent_mode_override": "OFF"}""",
            Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("off", document.RootElement.GetProperty("consent_mode_override").GetString());
    }

    [RequiresDockerTheory]
    [InlineData("Shared.Example.com")]
    [InlineData("www.www.www.shared.example.com")]
    public async Task Create_AHostAnotherTenantAlreadyServes_Is409DomainTaken(string host)
    {
        Fixture fixture = await SeedAsync("domains-taken");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "domains-taken-other", cancellationToken: Ct);
        _ = await TestSeed.DomainAsync(Database, otherTenant, "shared.example.com", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/domains",
            $$"""{"host": "{{host}}"}""",
            Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.DomainTaken, document.RootElement.GetProperty("type").GetString());
    }

    [RequiresDockerFact]
    public async Task Get_AndList_ShowOnlyTheTenantsOwnDomains()
    {
        Fixture fixture = await SeedAsync("domains-scope");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "domains-scope-other", cancellationToken: Ct);
        Guid theirs = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("domains-scope-other"), cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage own = await fixture.Key.GetAsync(client, "/api/v1/domains/" + fixture.DomainId.ToString(), Ct);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await own.Content.ReadAsStringAsync(Ct));
        Assert.Equal(fixture.DomainHost, document.RootElement.GetProperty("host").GetString());

        using HttpResponseMessage foreign = await fixture.Key.GetAsync(client, "/api/v1/domains/" + theirs.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        using HttpResponseMessage list = await fixture.Key.GetAsync(client, "/api/v1/domains", Ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using JsonDocument page = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, page.RootElement.GetProperty("items").GetArrayLength());
        Assert.Equal(fixture.DomainId, page.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [RequiresDockerFact]
    public async Task Patch_ChangesTheFlagsAndTheOverride_AndRefusesToWidenTheConsentMode()
    {
        Fixture fixture = await SeedAsync("domains-patch");
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = "/api/v1/domains/" + fixture.DomainId.ToString();

        using HttpResponseMessage patched = await fixture.Key.PatchRawAsync(
            client,
            path,
            """{"is_default": true, "is_active": false, "consent_mode_override": "off"}""",
            Ct);

        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await patched.Content.ReadAsStringAsync(Ct));
        Assert.True(document.RootElement.GetProperty("is_default").GetBoolean());
        Assert.False(document.RootElement.GetProperty("is_active").GetBoolean());
        Assert.Equal("off", document.RootElement.GetProperty("consent_mode_override").GetString());
        Assert.False(await Sql.ScalarAsync<bool>(Database.DataSource, "SELECT is_active FROM domains WHERE id = $1", [fixture.DomainId], Ct));

        using HttpResponseMessage widened = await fixture.Key.PatchRawAsync(client, path, """{"consent_mode_override": "full"}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, widened.StatusCode);

        using HttpResponseMessage unknown = await fixture.Key.PatchRawAsync(client, "/api/v1/domains/" + Guid.NewGuid().ToString(), """{"is_active": true}""", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    /// <summary>The edge node writes these texts into each preview page, so one long text would take the memory of all tenants.</summary>
    [RequiresDockerFact]
    public async Task ATextOfAPreview_HasALimit_ForADomain_AShortLink_AndACampaign()
    {
        Fixture fixture = await SeedAsync("domains-long-text");
        _ = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "long", "https://example.com/", linkId: 6000, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string[] texts = ["title", "description", "site_name", "type", "twitter_card"];

        foreach ((HttpMethod method, string path, string member, string body) in ((HttpMethod, string, string, string)[])
                 [
                     (HttpMethod.Post, "domains", "default_og", """{"host": "long-#.example.com"}"""),
                     (HttpMethod.Patch, "domains/" + fixture.DomainId, "default_og", "{}"),
                     (HttpMethod.Post, "links", "og", $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": "https://example.com/"}"""),
                     (HttpMethod.Patch, "links/6000", "og", "{}"),
                     (HttpMethod.Post, "campaigns", "og", """{"name": "Long"}"""),
                 ])
        {
            foreach (string text in texts)
            {
                string permitted = await AnswerAsync(text, OgMeta.MaxTextLength);
                string refused = await AnswerAsync(text, OgMeta.MaxTextLength + 1);

                Assert.StartsWith("20", permitted, StringComparison.Ordinal);
                Assert.Equal($"400 {member}.{text}", refused);
            }

            // White space alone is no image, but it would be stored.
            Assert.Equal($"400 {member}.image_url", await AnswerAsync("image_url", TargetUrlPolicy.MaxUrlLength + 1, ' '));

            async Task<string> AnswerAsync(string text, int length, char character = 'a')
            {
                JsonObject request = JsonNode.Parse(body.Replace("#", text.Replace('_', '-'), StringComparison.Ordinal))!.AsObject();
                request[member] = new JsonObject { [text] = new string(character, length) };
                using HttpResponseMessage response =
                    await fixture.Key.SendRawAsync(client, method, "/api/v1/" + path, request.ToJsonString(), headers: null, Ct);
                JsonNode answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

                return (int)response.StatusCode + " " + string.Join(' ', answer["errors"]?.AsObject().Select(error => error.Key) ?? []);
            }
        }
    }

    [RequiresDockerFact]
    public async Task Delete_RefusesAHostThatStillServesLinks_AndRemovesAnEmptyOne()
    {
        Fixture fixture = await SeedAsync("domains-delete");
        Guid empty = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("domains-delete-empty"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "in-use", "https://example.com/", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage refused = await fixture.Key.DeleteAsync(client, "/api/v1/domains/" + fixture.DomainId.ToString(), Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.DomainInUse, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM domains WHERE id = $1", [fixture.DomainId], Ct));

        using HttpResponseMessage removed = await fixture.Key.DeleteAsync(client, "/api/v1/domains/" + empty.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM domains WHERE id = $1", [empty], Ct));

        using HttpResponseMessage again = await fixture.Key.DeleteAsync(client, "/api/v1/domains/" + empty.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    /// <summary>
    /// The control plane can see names that exist only in the network of the operator. A tenant must not learn from a check
    /// which of them exist.
    /// </summary>
    [RequiresDockerFact]
    public async Task Verify_AHostWithAPrivateAddress_AnswersAsForAHostThatDoesNotResolve()
    {
        string known = TestSeed.UniqueHost("domains-verify-known");
        string unknown = TestSeed.UniqueHost("domains-verify-unknown");
        Guid tenantId = await TestSeed.TenantAsync(Database, "domains-verify-private", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            replaceServices: services => services.AddSingleton<IHostAddressResolver>(new PrivateHost(known)));
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct);
        using HttpClient client = control.CreateDirectClient();

        string privateAddress = await ChecksAsync(known);

        Assert.Equal(await ChecksAsync(unknown), privateAddress);
        Assert.Contains("dns.unresolved", privateAddress, StringComparison.Ordinal);
        Assert.Contains("tls.unreachable", privateAddress, StringComparison.Ordinal);

        async Task<string> ChecksAsync(string host)
        {
            Guid domain = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
            _ = await TestSeed.AppAsync(Database, tenantId, domain, "ios", $"com.example.{host[..8]}{domain:N}", "ABCDE12345", cancellationToken: Ct);
            using HttpResponseMessage response = await key.SendRawAsync(
                client, HttpMethod.Post, "/api/v1/domains/" + domain.ToString() + "/verify", null, null, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using JsonDocument run = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

            return run.RootElement.GetProperty("checks").GetRawText();
        }
    }

    [RequiresDockerFact]
    public async Task Verify_AHostThatDoesNotResolve_ReportsEveryCheckAsFailed_AndKeepsTheHistory()
    {
        Fixture fixture = await SeedAsync("domains-verify-unresolved");
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = "/api/v1/domains/" + fixture.DomainId.ToString();

        using HttpResponseMessage response = await fixture.Key.SendRawAsync(client, HttpMethod.Post, path + "/verify", null, null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        JsonElement run = document.RootElement;
        Assert.Equal(fixture.DomainId, run.GetProperty("domain_id").GetGuid());
        Assert.Equal(fixture.DomainHost, run.GetProperty("host").GetString());
        Assert.False(run.GetProperty("ok").GetBoolean());

        JsonElement checks = run.GetProperty("checks");
        Assert.True(checks.GetArrayLength() >= 3, "a verification run reports dns, tls and the two association files");
        JsonElement dns = FindCheck(checks, "dns");
        Assert.Equal("failed", dns.GetProperty("status").GetString());
        Assert.Contains(dns.GetProperty("codes").EnumerateArray(), code => code.GetString() == "dns.unresolved");

        using HttpResponseMessage history = await fixture.Key.GetAsync(client, path + "/verifications", Ct);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using JsonDocument records = JsonDocument.Parse(await history.Content.ReadAsStringAsync(Ct));
        JsonElement items = records.RootElement.GetProperty("items");
        Assert.Equal(checks.GetArrayLength(), items.GetArrayLength());
        Assert.Equal("failed", FindCheck(checks, "tls").GetProperty("status").GetString());

        // No application is paired with the host, so no association file is expected and those
        // two checks pass on their own terms. The history records every check as the run
        // reported it.
        foreach (JsonElement check in checks.EnumerateArray())
        {
            string kind = check.GetProperty("kind").GetString()!;
            JsonElement recorded = Assert.Single(
                items.EnumerateArray(),
                item => string.Equals(item.GetProperty("kind").GetString(), kind, StringComparison.Ordinal));
            Assert.Equal(check.GetProperty("status").GetString(), recorded.GetProperty("status").GetString());
        }

        Assert.Equal(
            (long)checks.GetArrayLength(),
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM domain_verifications WHERE domain_id = $1",
                [fixture.DomainId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Verify_AReachableHostWithoutAssociationFiles_PassesDnsAndFailsTheFiles()
    {
        // example.com resolves publicly and answers 404 for both association files. With an iOS
        // and an Android application paired, both files are expected: DNS passes, the transport
        // passes, and both file checks fail for the reason an operator has to fix.
        Fixture fixture = await SeedAsync("domains-verify-reachable");
        Guid id = await TestSeed.DomainAsync(Database, fixture.TenantId, "example.com", cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, fixture.TenantId, id, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        _ = await TestSeed.AppAsync(
            Database,
            fixture.TenantId,
            id,
            "android",
            "com.example.app",
            playSigningFingerprints: ["AB:5C:" + string.Join(":", Enumerable.Repeat("00", 30))],
            cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/domains/" + id.ToString() + "/verify", null, null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        JsonElement run = document.RootElement;
        Assert.False(run.GetProperty("ok").GetBoolean());
        JsonElement checks = run.GetProperty("checks");
        Assert.Equal("ok", FindCheck(checks, "dns").GetProperty("status").GetString());
        Assert.Equal("failed", FindCheck(checks, "aasa").GetProperty("status").GetString());
        Assert.Equal("failed", FindCheck(checks, "assetlinks").GetProperty("status").GetString());
    }

    [RequiresDockerFact]
    public async Task Verify_AnotherTenantsDomain_Is404AndRecordsNothing()
    {
        Fixture fixture = await SeedAsync("domains-verify-foreign");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "domains-verify-foreign-other", cancellationToken: Ct);
        Guid theirs = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("domains-verify-foreign-other"), cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/domains/" + theirs.ToString() + "/verify", null, null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM domain_verifications WHERE domain_id = $1", [theirs], Ct));
    }

    /// <summary>
    /// Anybody can claim a host before its owner does. A domain that is switched off can also have served before the
    /// operator asked for a proof. The DNS record decides between the two, and without it only an empty claim runs out.
    /// The mark of the first click is enough to say that a domain served: its click events are deleted after some time.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("nothing", 2, "switched off", false, HttpStatusCode.Created)]
    [InlineData("nothing", 0, "switched off", false, HttpStatusCode.Conflict)]
    [InlineData("nothing", 2, "verified and switched off", false, HttpStatusCode.Conflict)]
    [InlineData("nothing", 2, "verified and switched off", true, HttpStatusCode.Conflict)]
    [InlineData("a link", 2, "switched off", false, HttpStatusCode.Conflict)]
    [InlineData("a link", 0, "switched off", true, HttpStatusCode.Created)]
    [InlineData("a link", 2, "active", true, HttpStatusCode.Created)]
    [InlineData("nothing", 2, "active", false, HttpStatusCode.Conflict)]
    [InlineData("a used quarantined link", 2, "active", true, HttpStatusCode.Conflict)]
    [InlineData("a quarantined link", 2, "switched off", false, HttpStatusCode.Conflict)]
    [InlineData("a quarantined link", 0, "switched off", true, HttpStatusCode.Created)]
    [InlineData("a used quarantined link", 2, "switched off", true, HttpStatusCode.Conflict)]
    [InlineData("an app", 2, "switched off", false, HttpStatusCode.Conflict)]
    [InlineData("nothing", 50, "served and switched off", false, HttpStatusCode.Conflict)]
    [InlineData("a link", 50, "served and switched off", true, HttpStatusCode.Created)]
    [InlineData("a quarantined link", 50, "served and switched off", true, HttpStatusCode.Conflict)]
    public async Task Create_OfAHostOfAnotherTenant_NeedsTheDnsRecordOrAnOldEmptyClaim(
        string content,
        int ageInDays,
        string state,
        bool proven,
        HttpStatusCode answer)
    {
        Fixture fixture = await SeedAsync("domains-claimed", requireOwnership: true);
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid other = await TestSeed.TenantAsync(Database, "domains-claimed-other", cancellationToken: Ct);
        string host = TestSeed.UniqueHost("domains-claimed-host");
        Guid claim = await TestSeed.DomainAsync(Database, other, host, isActive: state == "active", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            UPDATE domains
            SET created_at = now() - make_interval(days => $2), ownership_verified_at = CASE WHEN $3 THEN now() END,
                first_click_at = CASE WHEN $4 THEN now() - interval '40 days' END
            WHERE id = $1
            """,
            [claim, ageInDays, state == "verified and switched off", state == "served and switched off"],
            Ct);

        if (content == "an app")
        {
            _ = await TestSeed.AppAsync(Database, other, claim, "android", "com.example.claimed", cancellationToken: Ct);
        }
        else if (content != "nothing")
        {
            long link = await TestSeed.LinkAsync(
                Database,
                other,
                claim,
                "claimed",
                "https://example.com/",
                quarantinedAt: content.EndsWith("quarantined link", StringComparison.Ordinal) ? DateTimeOffset.UtcNow : null,
                cancellationToken: Ct);

            // Only the edge node stores clicks, and only while the domain is active.
            if (content == "a used quarantined link")
            {
                await TestSeed.ClickEventAsync(
                    Database, other, link, "used-link", DateTimeOffset.UtcNow.AddHours(-1), cancellationToken: Ct);
            }
        }

        if (proven)
        {
            _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        }

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct);

        Assert.Equal(answer, response.StatusCode);
        Assert.Equal(
            answer == HttpStatusCode.Created ? fixture.TenantId : other,
            await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT tenant_id FROM domains WHERE host = $1::citext", [host], Ct));

        if (answer == HttpStatusCode.Created)
        {
            Assert.Equal(
                [$"domain.updated {claim} {host} {(proven ? "proven_by_other_tenant" : "claim_expired")} true"],
                await Sql.StringsAsync(
                    Database.DataSource,
                    """
                    SELECT concat_ws(' ', a.action, a.subject_id, a.metadata->>'host', a.metadata->>'reason',
                                     (d.host = (a.metadata->>'new_host')::citext AND NOT d.is_active)::text)
                    FROM audit_log a
                    JOIN domains d ON d.id::text = a.subject_id
                    WHERE a.tenant_id = $1
                    """,
                    [other],
                    Ct));

            return;
        }

        // An owner whose record is already there must not be told to publish it.
        using JsonDocument problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), default, Ct);
        string detail = problem.RootElement.GetProperty("detail").GetString()!;
        string record = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        Assert.Equal(!proven, detail.Contains(record, StringComparison.Ordinal));
        Assert.Equal(!proven, detail.Contains("_kyberware-verify." + host, StringComparison.Ordinal));
        Assert.Equal(proven, detail.Contains("operator", StringComparison.Ordinal));
        Assert.Equal(proven ? null : "_kyberware-verify." + host, Member("ownership_txt_host"));
        Assert.Equal(proven ? null : record, Member("ownership_txt_value"));

        string? Member(string name) =>
            problem.RootElement.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
    }

    /// <summary>The retention worker deletes the click events after some time. What they prove has to stay.</summary>
    [RequiresDockerFact]
    public async Task Create_AfterTheClicksOfAQuarantinedLinkAreDeleted_StillAsksTheOperator()
    {
        Fixture fixture = await SeedAsync(
            "domains-old-clicks",
            requireOwnership: true,
            settings => settings["Kyberware:Privacy:Retention:RawDays"] = "30");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid other = await TestSeed.TenantAsync(Database, "domains-old-clicks-other", cancellationToken: Ct);
        string host = TestSeed.UniqueHost("domains-old-clicks-host");
        Guid claim = await TestSeed.DomainAsync(Database, other, host, isActive: false, cancellationToken: Ct);
        long link = await TestSeed.LinkAsync(
            Database, other, claim, "used", "https://example.com/", quarantinedAt: DateTimeOffset.UtcNow, cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, other, link, "old-click", DateTimeOffset.UtcNow.AddDays(-45), cancellationToken: Ct);
        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);

        _ = await fixture.Host.Services.GetRequiredService<IRollupService>().RunAsync(Ct);
        RetentionRunResult retention = await fixture.Host.Services.GetRequiredService<IRetentionService>().RunAsync(Ct);

        Assert.NotEmpty(retention.PartitionsDropped);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM click_events", cancellationToken: Ct));

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("operator", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(
            other,
            await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT tenant_id FROM domains WHERE host = $1::citext", [host], Ct));
    }

    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_WhenTheOperatorAsksForNoProof_TakesAHostOnlyWithTheDnsRecord(bool isActive)
    {
        Fixture fixture = await SeedAsync("domains-no-proof");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid other = await TestSeed.TenantAsync(Database, "domains-no-proof-other", cancellationToken: Ct);
        string host = TestSeed.UniqueHost("domains-no-proof-host");
        Guid claim = await TestSeed.DomainAsync(Database, other, host, isActive: isActive, cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE domains SET created_at = now() - interval '2 days' WHERE id = $1", [claim], Ct);

        using HttpResponseMessage refused = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(
            claim, await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT id FROM domains WHERE host = $1::citext", [host], Ct));

        // The answer has the record that decides, because the tenant has no domain yet that could show it.
        string record = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal("_kyberware-verify." + host, problem.RootElement.GetProperty("ownership_txt_host").GetString());
        Assert.Equal(record, problem.RootElement.GetProperty("ownership_txt_value").GetString());

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            $"{fixture.TenantId} true",
            await Sql.ScalarAsync<string>(
                Database.DataSource, "SELECT concat_ws(' ', tenant_id, is_active::text) FROM domains WHERE host = $1::citext", [host], Ct));
        Assert.Equal(
            "false",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT is_active::text FROM domains WHERE id = $1", [claim], Ct));
    }

    /// <summary>
    /// An active domain can have visitors, so the edge nodes have its short links and its association files in their caches.
    /// The new tenant must not serve them.
    /// </summary>
    [RequiresDockerFact]
    public async Task Create_ThatTakesAnActiveDomain_StopsItsShortLinksAndItsFilesOnEachEdgeNode()
    {
        Fixture fixture = await SeedAsync("domains-cached");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid other = await TestSeed.TenantAsync(Database, "domains-cached-other", cancellationToken: Ct);
        string host = TestSeed.UniqueHost("domains-cached-host");
        Guid claim = await TestSeed.DomainAsync(Database, other, host, cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, other, claim, "ios", "com.example.cached", "ABCDE12345", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, other, claim, "cached", "https://example.com/cached", cancellationToken: Ct);
        using HttpClient first = StartEdge().CreateDirectClient();
        using HttpClient second = StartEdge().CreateDirectClient();

        foreach (HttpClient edge in new[] { first, second })
        {
            Assert.Equal(HttpStatusCode.Found, await VisitAsync(edge, "/cached"));
            Assert.Equal(HttpStatusCode.OK, await VisitAsync(edge, "/.well-known/apple-app-site-association"));
        }

        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        foreach (HttpClient edge in new[] { first, second })
        {
            await Eventually.TrueAsync(
                async () => await VisitAsync(edge, "/cached") == HttpStatusCode.NotFound
                    && await VisitAsync(edge, "/.well-known/apple-app-site-association") == HttpStatusCode.NotFound,
                "the end of the short link and of the file",
                Ct,
                TimeSpan.FromSeconds(5));
        }

        async Task<HttpStatusCode> VisitAsync(HttpClient edge, string path)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, path);
            request.Headers.Host = host;
            using HttpResponseMessage answer = await edge.SendAsync(request, Ct);

            return answer.StatusCode;
        }
    }

    /// <summary>
    /// Without a value of the setting, the number of the tenants decides. The proof protects one tenant from another, and
    /// a tenant that is suspended can come back.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(null, false, false, true)]
    [InlineData("active", false, false, false)]
    [InlineData("suspended", false, false, false)]
    [InlineData("deleted", false, false, true)]
    [InlineData("active", true, false, true)]
    [InlineData("active", true, true, false)]
    public async Task Create_WithoutAValueOfTheSetting_NeedsTheProofFromTheSecondTenantOn(
        string? secondTenant,
        bool singleTenant,
        bool hasInstanceTenant,
        bool isActive)
    {
        Fixture fixture = await SeedAsync(
            "domains-default",
            requireOwnership: null,
            settings =>
            {
                settings["Kyberware:Control:SingleTenant"] = singleTenant ? "true" : "false";
                settings["Kyberware:Control:InstanceTenantId"] = hasInstanceTenant ? Guid.CreateVersion7().ToString() : "";
            });
        using HttpClient client = fixture.Host.CreateDirectClient();

        if (secondTenant is not null)
        {
            Guid other = await TestSeed.TenantAsync(Database, "domains-default-other", cancellationToken: Ct);
            _ = await Sql.ExecuteAsync(
                Database.DataSource, "UPDATE tenants SET status = $2 WHERE id = $1", [other, secondTenant], Ct);
        }

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{TestSeed.UniqueHost("domains-default-new")}}"}""", Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument domain = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(isActive, domain.RootElement.GetProperty("is_active").GetBoolean());
        Assert.Equal(!isActive, domain.RootElement.TryGetProperty("ownership_txt_value", out JsonElement value)
            && value.ValueKind == JsonValueKind.String);
    }

    [RequiresDockerFact]
    public async Task ASecondTenant_StopsNoActiveDomain_ButNobodyCanSwitchOneOnWithoutTheProof()
    {
        Fixture fixture = await SeedAsync("domains-second-tenant", requireOwnership: null);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = "/api/v1/domains/" + fixture.DomainId.ToString();
        _ = await TestSeed.TenantAsync(Database, "domains-second-tenant-other", cancellationToken: Ct);

        using HttpResponseMessage changed = await fixture.Key.PatchRawAsync(
            client, path, """{"is_default": true, "is_active": true}""", Ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using (JsonDocument domain = JsonDocument.Parse(await changed.Content.ReadAsStringAsync(Ct)))
        {
            Assert.True(domain.RootElement.GetProperty("is_active").GetBoolean());
            Assert.Equal(
                "_kyberware-verify." + fixture.DomainHost, domain.RootElement.GetProperty("ownership_txt_host").GetString());
        }

        using HttpResponseMessage off = await fixture.Key.PatchRawAsync(client, path, """{"is_active": false}""", Ct);
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        using HttpResponseMessage on = await fixture.Key.PatchRawAsync(client, path, """{"is_active": true}""", Ct);
        Assert.Equal(HttpStatusCode.Conflict, on.StatusCode);
        using (JsonDocument problem = JsonDocument.Parse(await on.Content.ReadAsStringAsync(Ct)))
        {
            Assert.Equal(ProblemCodes.DomainNotVerified, problem.RootElement.GetProperty("type").GetString());
        }

        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, fixture.DomainHost);
        using HttpResponseMessage verified = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, path + "/verify", null, null, Ct);
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        Assert.Equal(
            "true",
            await Sql.ScalarAsync<string>(
                Database.DataSource, "SELECT is_active::text FROM domains WHERE id = $1", [fixture.DomainId], Ct));
    }

    /// <summary>A verification waits for DNS, and the domain can change in the meantime.</summary>
    [RequiresDockerTheory]
    [InlineData("verify-ownership")]
    [InlineData("verify")]
    public async Task Verify_WhileTheDomainChanges_KeepsBothChanges(string route)
    {
        Fixture fixture = await SeedAsync("domains-verify-change", requireOwnership: true);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = "/api/v1/domains/" + fixture.DomainId.ToString();
        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, fixture.DomainHost);
        _dns.DuringLookup = async () =>
        {
            using HttpResponseMessage tightened = await fixture.Key.PatchRawAsync(
                client, path, """{"consent_mode_override": "off", "is_active": false}""", Ct);
            Assert.Equal(HttpStatusCode.OK, tightened.StatusCode);
        };

        using HttpResponseMessage response = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, path + "/" + route, null, null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "off true true",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT concat_ws(' ', consent_mode_override, is_active::text, (ownership_verified_at IS NOT NULL)::text) FROM domains WHERE id = $1",
                [fixture.DomainId],
                Ct));
    }

    [RequiresDockerTheory]
    [InlineData("verify-ownership")]
    [InlineData("verify")]
    public async Task Verify_OfADomainThatIsDeletedInTheMeantime_Is404(string route)
    {
        Fixture fixture = await SeedAsync("domains-verify-deleted", requireOwnership: true);
        using HttpClient client = fixture.Host.CreateDirectClient();
        _dns.DuringLookup = () =>
            Sql.ExecuteAsync(Database.DataSource, "DELETE FROM domains WHERE id = $1", [fixture.DomainId], Ct);

        using HttpResponseMessage response = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/domains/" + fixture.DomainId.ToString() + "/" + route, null, null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [RequiresDockerTheory]
    [InlineData("verify-ownership", true)]
    [InlineData("verify", true)]
    [InlineData("verify", false)]
    public async Task Verify_WhileAnotherTenantTakesTheHost_ReportsAFailedCheck(string route, bool proven)
    {
        Fixture fixture = await SeedAsync("domains-verify-lost", requireOwnership: true);
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid other = await TestSeed.TenantAsync(Database, "domains-verify-lost-other", cancellationToken: Ct);

        if (proven)
        {
            _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, fixture.DomainHost);
        }

        _dns.DuringLookup = async () =>
        {
            _ = await Sql.ExecuteAsync(
                Database.DataSource,
                "UPDATE domains SET host = 'lost.invalid', is_active = false WHERE id = $1",
                [fixture.DomainId],
                Ct);
            _ = await TestSeed.DomainAsync(Database, other, fixture.DomainHost, isActive: false, cancellationToken: Ct);
        };

        using HttpResponseMessage response = await fixture.Key.SendRawAsync(
            client, HttpMethod.Post, "/api/v1/domains/" + fixture.DomainId.ToString() + "/" + route, null, null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument report = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), default, Ct);
        Assert.False(report.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("lost.invalid", report.RootElement.GetProperty("host").GetString());
        Assert.Equal(
            "lost.invalid false true",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT concat_ws(' ', host, is_active::text, (ownership_verified_at IS NULL)::text) FROM domains WHERE id = $1",
                [fixture.DomainId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Create_ByTheProvenOwnerOfTheHost_LeavesTheOtherDomainAndItsLinks()
    {
        // The domain can have served before the operator asked for a proof, so the takeover deletes nothing.
        Fixture fixture = await SeedAsync("domains-takeover", requireOwnership: true);
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid squatter = await TestSeed.TenantAsync(Database, "domains-takeover-squatter", cancellationToken: Ct);
        string host = TestSeed.UniqueHost("domains-takeover-claimed");
        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        Guid claim = await TestSeed.DomainAsync(Database, squatter, host, isActive: false, cancellationToken: Ct);
        long reported = await TestSeed.LinkAsync(Database, squatter, claim, "one", "https://example.com/", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, squatter, claim, "two", "https://example.com/", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason) VALUES ($1, $2, 'phishing')",
            [reported, squatter],
            Ct);

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            fixture.TenantId,
            await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT tenant_id FROM domains WHERE host = $1::citext", [host], Ct));
        Assert.EndsWith(
            ".invalid",
            await Sql.ScalarAsync<string>(
                Database.DataSource, "SELECT host::text FROM domains WHERE id = $1 AND NOT is_active AND NOT is_default", [claim], Ct),
            StringComparison.Ordinal);
        Assert.Equal(
            2L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links WHERE domain_id = $1", [claim], Ct));
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM abuse_reports WHERE tenant_id = $1", [squatter], Ct));
        Assert.Equal(
            [$"domain.updated system {claim} {host} proven_by_other_tenant"],
            await Sql.StringsAsync(
                Database.DataSource,
                """
                SELECT concat_ws(' ', action, actor_type, subject_id, metadata->>'host', metadata->>'reason')
                FROM audit_log
                WHERE tenant_id = $1
                """,
                [squatter],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Create_OfAHostThatTheTenantItselfClaimed_IsRefusedAlsoWhenTheClaimIsStale()
    {
        // A script that registers its domains on each run must not lose anything after a day.
        Fixture fixture = await SeedAsync("domains-own-claim", requireOwnership: true);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string host = TestSeed.UniqueHost("domains-own-claimed");
        Guid claim = await TestSeed.DomainAsync(Database, fixture.TenantId, host, isActive: false, cancellationToken: Ct);
        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE domains SET created_at = now() - interval '2 days' WHERE id = $1", [claim], Ct);

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(
            client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.DoesNotContain("txt", await response.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            claim, await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT id FROM domains WHERE host = $1::citext", [host], Ct));
    }

    private static JsonElement FindCheck(JsonElement checks, string kind)
    {
        foreach (JsonElement check in checks.EnumerateArray())
        {
            if (string.Equals(check.GetProperty("kind").GetString(), kind, StringComparison.Ordinal))
            {
                return check;
            }
        }

        throw new Xunit.Sdk.XunitException("no verification check of kind " + kind);
    }

    private async Task<Fixture> SeedAsync(
        string name,
        bool? requireOwnership = false,
        Action<Dictionary<string, string?>>? configure = null)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl(
            settings =>
            {
                settings["Kyberware:Control:RequireDomainOwnershipVerification"] = requireOwnership switch
                {
                    true => "true",
                    false => "false",
                    null => "",
                };
                configure?.Invoke(settings);
            },
            replaceServices: services => services.AddSingleton<IDnsTxtResolver>(_dns));
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);
        return new Fixture(controlHost, key, tenantId, domainId, host);
    }

    private sealed class PrivateHost(string host) : IHostAddressResolver
    {
        public Task<IPAddress[]> ResolveAsync(string name, CancellationToken cancellationToken) =>
            name == host
                ? Task.FromResult<IPAddress[]>([IPAddress.Parse("10.0.0.5")])
                : Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound));
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        Guid DomainId,
        string DomainHost);
}
