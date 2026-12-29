using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Tenants, API keys and the JWKS document through HTTP against a real PostgreSQL: a tenant reads
/// itself, its owner changes its name and its consent mode, only the instance operator provisions, lists,
/// suspends and deletes tenants, keys are issued once in the clear with a role no stronger than
/// the issuer's, listed by prefix, and stop authenticating once they are revoked or their tenant
/// is suspended.
/// </summary>
/// <remarks>
/// The instance operator is whichever tenant <c>Kyberware:Control:InstanceTenantId</c> names; the tests
/// that need one start the host with that setting pointed at their own tenant.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class TenantsAndApiKeysHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Me = "/api/v1/tenants/me";

    /// <summary>Bodies that no tenant can store, and the fields that the answer names.</summary>
    public static TheoryData<string, string[]> UnusableChanges => new()
    {
        { """{"name": "   "}""", ["name"] },
        { "{\"name\": \"" + new string('a', 201) + "\"}", ["name"] },
        { """{"name": "Acme\u0000Group"}""", ["name"] },
        { """{"name": "Acme\nGroup", "consent_mode": "off"}""", ["name"] },
        { """{"name": "Acme Group", "consent_mode": "loose"}""", ["consent_mode"] },
        { """{"name": "", "consent_mode": ""}""", ["name", "consent_mode"] },
    };

    [RequiresDockerFact]
    public async Task Me_ReturnsTheCallersOwnTenant_EvenForAViewer()
    {
        Fixture fixture = await SeedAsync("tenants-me", asOperator: false);
        ControlCredentials viewer = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "viewer", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await viewer.GetAsync(client, "/api/v1/tenants/me", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(fixture.TenantId, document.RootElement.GetProperty("id").GetGuid());
        Assert.Equal("tenants-me", document.RootElement.GetProperty("slug").GetString());
        Assert.Equal("active", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("aggregate_only", document.RootElement.GetProperty("consent_mode").GetString());
    }

    [RequiresDockerFact]
    public async Task Me_AnOwnerChangesNameAndConsentMode_WithoutTheOperator()
    {
        Fixture fixture = await SeedAsync("tenants-own", asOperator: false);
        Guid other = await TestSeed.TenantAsync(Database, "tenants-own-other", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using (HttpResponseMessage widened = await fixture.Key.PatchRawAsync(
            client, Me, """{"name": "  Acme Group ", "consent_mode": "FULL"}""", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, widened.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await widened.Content.ReadAsStringAsync(Ct));
            Assert.Equal(fixture.TenantId, document.RootElement.GetProperty("id").GetGuid());
            Assert.Equal("Acme Group", document.RootElement.GetProperty("name").GetString());
            Assert.Equal("full", document.RootElement.GetProperty("consent_mode").GetString());
        }

        using (HttpResponseMessage tightened = await fixture.Key.PatchRawAsync(client, Me, """{"consent_mode": "off"}""", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, tightened.StatusCode);
        }

        Assert.Equal("tenants-own|Acme Group|off|active", await TenantAsync(fixture.TenantId));
        Assert.Equal("tenants-own-other|tenants-own-other|aggregate_only|active", await TenantAsync(other));

        // Each entry is in the trail of the tenant and has only the values that the change replaced.
        Assert.Equal(
            [
                fixture.TenantId + """ {"slug": "tenants-own", "consent_mode_to": "off", "consent_mode_from": "full"}""",
                fixture.TenantId + """ {"slug": "tenants-own", "name_to": "Acme Group", "name_from": "tenants-own","""
                    + """ "consent_mode_to": "full", "consent_mode_from": "aggregate_only"}""",
            ],
            await ChangesOfAsync(fixture.TenantId));
    }

    [RequiresDockerTheory]
    [InlineData("admin", "[]")]
    [InlineData("editor", "[]")]
    [InlineData("viewer", "[]")]
    [InlineData("owner", """["tenants:read", "keys:write"]""")]
    public async Task Me_WithoutTheRightToChange_IsRefusedAndChangesNothing(string role, string scopes)
    {
        Fixture fixture = await SeedAsync("tenants-own-refused", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();
        ControlCredentials key = await IssueKeyAsync(fixture, client, role, scopes);

        using HttpResponseMessage response = await key.PatchRawAsync(client, Me, """{"name": "Renamed", "consent_mode": "full"}""", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("tenants-own-refused|tenants-own-refused|aggregate_only|active", await TenantAsync(fixture.TenantId));
        Assert.Empty(await ChangesOfAsync(fixture.TenantId));
    }

    /// <summary>A setting that decides about privacy must fail loudly when the body has a typo.</summary>
    [RequiresDockerTheory]
    [InlineData("""{"status": "suspended"}""", "status")]
    [InlineData("""{"name": "Renamed", "status": "suspended"}""", "status")]
    [InlineData("""{"slug": "renamed"}""", "slug")]
    [InlineData("""{"name": "Renamed", "consentMode": "off"}""", "consentMode")]
    public async Task Me_RefusesWhatATenantDoesNotDecide(string body, string member)
    {
        // The operator has no more rights on this route than any other owner.
        Fixture fixture = await SeedAsync("tenants-own-unknown", asOperator: true);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PatchRawAsync(client, Me, body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(member, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("tenants-own-unknown|tenants-own-unknown|aggregate_only|active", await TenantAsync(fixture.TenantId));
        Assert.Empty(await ChangesOfAsync(fixture.TenantId));
    }

    [RequiresDockerTheory]
    [MemberData(nameof(UnusableChanges))]
    public async Task Patch_WithAnUnusableValue_IsValidationFailedOnEachField(string body, string[] fields)
    {
        Fixture fixture = await SeedAsync("tenants-unusable", asOperator: true);
        using HttpClient client = fixture.Host.CreateDirectClient();

        foreach (string path in new[] { Me, "/api/v1/tenants/" + fixture.TenantId.ToString() })
        {
            using HttpResponseMessage response = await fixture.Key.PatchRawAsync(client, path, body, Ct);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
            Assert.Equal(fields, document.RootElement.GetProperty("errors").EnumerateObject().Select(field => field.Name));
        }

        Assert.Equal("tenants-unusable|tenants-unusable|aggregate_only|active", await TenantAsync(fixture.TenantId));
        Assert.Empty(await ChangesOfAsync(fixture.TenantId));
    }

    [RequiresDockerTheory]
    [InlineData("{}")]
    [InlineData("""{"name": " tenants-same ", "consent_mode": "Aggregate_Only"}""")]
    public async Task Patch_WithNothingNew_AnswersTheTenantAndRecordsNothing(string body)
    {
        Fixture fixture = await SeedAsync("tenants-same", asOperator: true);
        using HttpClient client = fixture.Host.CreateDirectClient();

        foreach (string path in new[] { Me, "/api/v1/tenants/" + fixture.TenantId.ToString() })
        {
            using HttpResponseMessage response = await fixture.Key.PatchRawAsync(client, path, body, Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal("tenants-same", document.RootElement.GetProperty("name").GetString());
        }

        Assert.Empty(await ChangesOfAsync(fixture.TenantId));
    }

    [RequiresDockerFact]
    public async Task Me_OfATenantThatWasDeletedMeanwhile_Is404()
    {
        Fixture fixture = await SeedAsync("tenants-own-deleted", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();

        // This call puts the key into the cache. Another replica that deletes the tenant can reach this one late.
        using (HttpResponseMessage before = await fixture.Key.GetAsync(client, Me, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE tenants SET status = 'deleted' WHERE id = $1", [fixture.TenantId], Ct);

        using HttpResponseMessage response = await fixture.Key.PatchRawAsync(client, Me, """{"consent_mode": "full"}""", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("tenants-own-deleted|tenants-own-deleted|aggregate_only|deleted", await TenantAsync(fixture.TenantId));
        Assert.Empty(await ChangesOfAsync(fixture.TenantId));
    }

    [RequiresDockerFact]
    public async Task Tenants_AreListedAndReadOnlyByTheInstanceOperator()
    {
        Fixture plain = await SeedAsync("tenants-plain", asOperator: false);
        using HttpClient plainClient = plain.Host.CreateDirectClient();

        using HttpResponseMessage refused = await plain.Key.GetAsync(plainClient, "/api/v1/tenants", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        Fixture operatorFixture = await SeedAsync("tenants-operator", asOperator: true);
        using HttpClient client = operatorFixture.Host.CreateDirectClient();

        using HttpResponseMessage list = await operatorFixture.Key.GetAsync(client, "/api/v1/tenants", Ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using JsonDocument page = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct));
        Assert.True(page.RootElement.GetProperty("items").GetArrayLength() >= 2, "both seeded tenants are listed");

        using HttpResponseMessage one = await operatorFixture.Key.GetAsync(client, "/api/v1/tenants/" + plain.TenantId.ToString(), Ct);
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await one.Content.ReadAsStringAsync(Ct));
        Assert.Equal("tenants-plain", document.RootElement.GetProperty("slug").GetString());

        using HttpResponseMessage unknown = await operatorFixture.Key.GetAsync(client, "/api/v1/tenants/" + Guid.NewGuid().ToString(), Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [RequiresDockerFact]
    public async Task InSingleTenantMode_TheOnlyTenantAdministersTheInstance_AndASecondOneIsRefused()
    {
        Fixture fixture = await SeedAsync(
            "single-tenant", asOperator: false, settings => settings["Kyberware:Control:SingleTenant"] = "true");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage list = await fixture.Key.GetAsync(client, "/api/v1/tenants", Ct);
        using HttpResponseMessage second = await fixture.Key.PostRawAsync(
            client, "/api/v1/tenants", """{"slug": "second-tenant", "name": "Second"}""", Ct);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await second.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.SingleTenantLimit, problem.RootElement.GetProperty("type").GetString());

        // Without this tenant, no key and no sign-in would work, and nobody could make it active again.
        await AssertTheOwnTenantStaysAsync(fixture, client);

        // As soon as there are two tenants, the setting makes nobody the operator.
        _ = await TestSeed.TenantAsync(Database, "single-tenant-other", cancellationToken: Ct);
        using HttpResponseMessage refused = await fixture.Key.GetAsync(client, "/api/v1/tenants", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [RequiresDockerFact]
    public async Task TheTenantOfTheInstanceOperator_CannotBeSuspendedOrDeleted()
    {
        Fixture fixture = await SeedAsync("tenants-own-operator", asOperator: true);
        using HttpClient client = fixture.Host.CreateDirectClient();

        await AssertTheOwnTenantStaysAsync(fixture, client);
    }

    [RequiresDockerFact]
    public async Task Create_ATenant_Is201_NormalisesTheSlug_AndRefusesADuplicate()
    {
        Fixture fixture = await SeedAsync("tenants-create", asOperator: true);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/tenants",
            """{"slug": "  Acme-Corp ", "name": "Acme Corporation", "consent_mode": "FULL"}""",
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Guid id = document.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("/api/v1/tenants/" + id.ToString(), created.Headers.Location?.ToString());
        Assert.Equal("acme-corp", document.RootElement.GetProperty("slug").GetString());
        Assert.Equal("Acme Corporation", document.RootElement.GetProperty("name").GetString());
        Assert.Equal("full", document.RootElement.GetProperty("consent_mode").GetString());
        Assert.Equal("active", document.RootElement.GetProperty("status").GetString());

        using HttpResponseMessage duplicate = await fixture.Key.PostRawAsync(
            client, "/api/v1/tenants", """{"slug": "ACME-CORP", "name": "Again"}""", Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.Base + "tenant-slug-taken", problem.RootElement.GetProperty("type").GetString());

        using HttpResponseMessage defaulted = await fixture.Key.PostRawAsync(
            client, "/api/v1/tenants", """{"slug": "plain-tenant", "name": "Plain"}""", Ct);
        Assert.Equal(HttpStatusCode.Created, defaulted.StatusCode);
        using JsonDocument plain = JsonDocument.Parse(await defaulted.Content.ReadAsStringAsync(Ct));
        Assert.Equal("aggregate_only", plain.RootElement.GetProperty("consent_mode").GetString());
    }

    [RequiresDockerTheory]
    [InlineData("""{"slug": "ab", "name": "Too short"}""", "slug")]
    [InlineData("""{"slug": "no name", "name": "Spaces are not allowed"}""", "slug")]
    [InlineData("""{"slug": "no-name", "name": "   "}""", "name")]
    [InlineData("""{"slug": "null-in-name", "name": "Acme\u0000Group"}""", "name")]
    [InlineData("""{"slug": "bad-consent", "name": "Bad", "consent_mode": "loose"}""", "consent_mode")]
    public async Task Create_ATenant_WithAnUnusableDescription_IsValidationFailedOnTheField(string body, string field)
    {
        Fixture fixture = await SeedAsync("tenants-invalid-" + field, asOperator: true);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(client, "/api/v1/tenants", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), "no error recorded for " + field);
    }

    [RequiresDockerFact]
    public async Task Patch_ATenant_ChangesNameAndConsent_AndSuspensionLocksItsKeysOut()
    {
        Fixture fixture = await SeedAsync("tenants-patch", asOperator: true);
        Guid customer = await TestSeed.TenantAsync(Database, "tenants-patch-customer", cancellationToken: Ct);
        ControlCredentials customerKey = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, customer, "owner", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = "/api/v1/tenants/" + customer.ToString();

        using HttpResponseMessage renamed = await fixture.Key.PatchRawAsync(client, path, """{"name": "Renamed", "consent_mode": "off"}""", Ct);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await renamed.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Renamed", document.RootElement.GetProperty("name").GetString());
        Assert.Equal("off", document.RootElement.GetProperty("consent_mode").GetString());
        Assert.Equal(
            [
                fixture.TenantId + """ {"slug": "tenants-patch-customer", "name_to": "Renamed", "name_from": "tenants-patch-customer","""
                    + """ "consent_mode_to": "off", "consent_mode_from": "aggregate_only"}""",
            ],
            await ChangesOfAsync(customer));

        using HttpResponseMessage invalidStatus = await fixture.Key.PatchRawAsync(client, path, """{"status": "deleted"}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidStatus.StatusCode);

        using HttpResponseMessage suspended = await fixture.Key.PatchRawAsync(client, path, """{"status": "suspended"}""", Ct);
        Assert.Equal(HttpStatusCode.OK, suspended.StatusCode);
        Assert.Equal(
            "suspended",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT status FROM tenants WHERE id = $1", [customer], Ct));

        // A suspended tenant's credential no longer authenticates anything.
        using HttpResponseMessage lockedOut = await customerKey.GetAsync(client, "/api/v1/links", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, lockedOut.StatusCode);

        string nobody = "/api/v1/tenants/" + Guid.NewGuid().ToString();

        using HttpResponseMessage unknown = await fixture.Key.PatchRawAsync(client, nobody, """{"name": "x"}""", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        // The values are checked first, so an unusable one is named also when there is no such tenant.
        using HttpResponseMessage unusable = await fixture.Key.PatchRawAsync(client, nobody, """{"consent_mode": "loose"}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unusable.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await unusable.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
    }

    [RequiresDockerFact]
    public async Task Delete_ATenant_Is204_AndTheTenantAndItsKeysVanish()
    {
        Fixture fixture = await SeedAsync("tenants-delete", asOperator: true);
        Guid customer = await TestSeed.TenantAsync(Database, "tenants-delete-customer", cancellationToken: Ct);
        ControlCredentials customerKey = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, customer, "owner", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = "/api/v1/tenants/" + customer.ToString();

        using HttpResponseMessage deleted = await fixture.Key.DeleteAsync(client, path, Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // The operator can still read the row, marked deleted: the audit trail needs the name
        // and the slug, and a deleted tenant is not an unknown one.
        using HttpResponseMessage gone = await fixture.Key.GetAsync(client, path, Ct);
        Assert.Equal(HttpStatusCode.OK, gone.StatusCode);
        using JsonDocument marked = JsonDocument.Parse(await gone.Content.ReadAsStringAsync(Ct));
        Assert.Equal("deleted", marked.RootElement.GetProperty("status").GetString());

        using HttpResponseMessage again = await fixture.Key.DeleteAsync(client, path, Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);

        // The list has it only when the operator asks for the deleted tenants.
        foreach ((string query, string[] slugs) in new (string, string[])[]
        {
            (string.Empty, ["tenants-delete"]),
            ("?include_deleted=false", ["tenants-delete"]),
            ("?include_deleted=true", ["tenants-delete", "tenants-delete-customer"]),
        })
        {
            using HttpResponseMessage list = await fixture.Key.GetAsync(client, "/api/v1/tenants" + query, Ct);
            using JsonDocument page = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct));
            Assert.Equal(slugs, page.RootElement.GetProperty("items").EnumerateArray().Select(tenant => tenant.GetProperty("slug").GetString()));
        }

        using HttpResponseMessage lockedOut = await customerKey.GetAsync(client, "/api/v1/links", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, lockedOut.StatusCode);

        // Soft deleted: the row stays for the audit trail, marked as such.
        Assert.Equal(
            "deleted",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT status FROM tenants WHERE id = $1", [customer], Ct));
    }

    [RequiresDockerFact]
    public async Task ApiKeys_AreIssuedOnceInTheClear_ListedByPrefix_ScopedAsRequested_AndRevocable()
    {
        Fixture fixture = await SeedAsync("keys-lifecycle", asOperator: false);
        Guid domainId = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("keys-lifecycle"), cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/api-keys",
            """{"name": "Reporting", "role": "Editor", "scopes": ["links:read", "Links:Read", "links:read"]}""",
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument issued = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Guid keyId = issued.RootElement.GetProperty("id").GetGuid();
        string secret = issued.RootElement.GetProperty("secret").GetString()!;
        string prefix = issued.RootElement.GetProperty("prefix").GetString()!;
        Assert.Equal("editor", issued.RootElement.GetProperty("role").GetString());
        // kyberware_<prefix>_<secret>: the prefix is the public part a list can show.
        Assert.Equal(prefix, secret.Split('_')[1]);

        // Stored as a prefix and a hash, never as the secret.
        Assert.Equal(prefix, await Sql.ScalarAsync<string>(Database.DataSource, "SELECT prefix FROM api_keys WHERE id = $1", [keyId], Ct));

        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, "/api/v1/api-keys", Ct);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        string listBody = await listed.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(secret, listBody, StringComparison.Ordinal);
        using JsonDocument page = JsonDocument.Parse(listBody);
        JsonElement mine = FindKey(page.RootElement.GetProperty("items"), keyId);
        Assert.Equal("Reporting", mine.GetProperty("name").GetString());
        Assert.Equal(prefix, mine.GetProperty("prefix").GetString());
        Assert.Equal("links:read", Assert.Single(mine.GetProperty("scopes").EnumerateArray()).GetString());
        Assert.False(
            mine.TryGetProperty("revoked_at", out JsonElement revokedAt) && revokedAt.ValueKind != JsonValueKind.Null,
            "a live key carries no revocation time");

        // The scope holds: the key reads links and cannot write them, whatever its role says.
        ControlCredentials scoped = ControlCredentials.FromToken(secret, fixture.TenantId);
        using (HttpResponseMessage read = await scoped.GetAsync(client, "/api/v1/links", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        using (HttpResponseMessage write = await scoped.PostRawAsync(
            client,
            "/api/v1/links",
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/"}"""),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        }

        using HttpResponseMessage revoked = await fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + keyId.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);

        using HttpResponseMessage again = await fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + keyId.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);

        using HttpResponseMessage hidden = await fixture.Key.GetAsync(client, "/api/v1/api-keys", Ct);
        using JsonDocument active = JsonDocument.Parse(await hidden.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain(active.RootElement.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == keyId);

        using HttpResponseMessage shown = await fixture.Key.GetAsync(client, "/api/v1/api-keys?include_revoked=true", Ct);
        using JsonDocument all = JsonDocument.Parse(await shown.Content.ReadAsStringAsync(Ct));
        Assert.NotEqual(JsonValueKind.Null, FindKey(all.RootElement.GetProperty("items"), keyId).GetProperty("revoked_at").ValueKind);
    }

    [RequiresDockerFact]
    public async Task ApiKeys_NullForTheScopes_IsRefused_BecauseAKeyWithoutScopesHasAllRightsOfItsRole()
    {
        Fixture fixture = await SeedAsync("keys-null-scopes", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage refused = await fixture.Key.PostRawAsync(
            client, "/api/v1/api-keys", """{"name": "Mistake", "role": "owner", "scopes": null}""", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal("scopes", Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM api_keys WHERE name = 'Mistake'", cancellationToken: Ct));

        // A client that leaves the member out, or sends an empty list, says it on purpose.
        foreach (string scopes in (string[])["", ", \"scopes\": []"])
        {
            using HttpResponseMessage created = await fixture.Key.PostRawAsync(
                client, "/api/v1/api-keys", "{\"name\": \"Full\", \"role\": \"viewer\"" + scopes + "}", Ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        Assert.Equal(
            2L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM api_keys WHERE name = 'Full' AND scopes = '{}'", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task ApiKeys_TheLastKeyThatCanManageKeys_CannotRevokeItself()
    {
        Fixture fixture = await SeedAsync("keys-last-manager", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string own = "/api/v1/api-keys/" + await KeyIdAsync("integration-tests");

        // None of these can issue a key for the tenant: one has expired, one is limited to other scopes, one
        // has a weaker role, and one belongs to somebody else.
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO api_keys (tenant_id, name, prefix, hash, role, scopes, expires_at)
            VALUES ($1, 'expired', 'expired0', '\x00', 'owner', '{}', now() - interval '1 minute'),
                   ($1, 'limited', 'limited0', '\x00', 'owner', '{links:read,links:write}', NULL),
                   ($1, 'admin', 'admin000', '\x00', 'admin', '{}', NULL),
                   ($2, 'foreign', 'foreign0', '\x00', 'owner', '{}', NULL)
            """,
            [fixture.TenantId, await TestSeed.TenantAsync(Database, "keys-last-manager-other", cancellationToken: Ct)],
            Ct);

        using (HttpResponseMessage refused = await fixture.Key.DeleteAsync(client, own, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
            Assert.Equal(ProblemCodes.WriteConflict, problem.RootElement.GetProperty("type").GetString());
            Assert.Contains("keys:write", problem.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log WHERE action = 'api_key.revoked'", cancellationToken: Ct));

        // Any other key can go, and one that does not exist is still not there.
        foreach (string name in new[] { "expired", "limited" })
        {
            using HttpResponseMessage revoked =
                await fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + await KeyIdAsync(name), Ct);
            Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        }

        using (HttpResponseMessage unknown = await fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + Guid.NewGuid().ToString(), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        // An owner key with the one scope it takes is a successor.
        _ = await LimitedOwnerKeyAsync(fixture, client);
        using HttpResponseMessage succeeded = await fixture.Key.DeleteAsync(client, own, Ct);
        Assert.Equal(HttpStatusCode.NoContent, succeeded.StatusCode);
    }

    [RequiresDockerFact]
    public async Task ApiKeys_ALeakedOwnerKey_CanBeRevokedByAnyKeyThatCanManageKeys()
    {
        // The rule for the last key protects the key that makes the call and no other. The most powerful key
        // of a tenant must not become the one that cannot be revoked when it leaks.
        Fixture fixture = await SeedAsync("keys-leaked", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();
        ControlCredentials limited = await LimitedOwnerKeyAsync(fixture, client);

        using HttpResponseMessage revoked =
            await limited.DeleteAsync(client, "/api/v1/api-keys/" + await KeyIdAsync("integration-tests"), Ct);

        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
    }

    [RequiresDockerFact]
    public async Task ApiKeys_ARevokedKeyStopsAuthenticating()
    {
        Fixture fixture = await SeedAsync("keys-revoked", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/api-keys", """{"name": "Short lived", "role": "viewer"}""", Ct);
        using JsonDocument issued = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Guid keyId = issued.RootElement.GetProperty("id").GetGuid();
        ControlCredentials shortLived = ControlCredentials.FromToken(issued.RootElement.GetProperty("secret").GetString()!, fixture.TenantId);

        using HttpResponseMessage revoked = await fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + keyId.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);

        // Never used before revocation, so no cached credential can vouch for it.
        using HttpResponseMessage refused = await shortLived.GetAsync(client, "/api/v1/tenants/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [RequiresDockerFact]
    public async Task ApiKeys_AKeyThatWasInUse_StopsAuthenticatingWhenTheCacheIsNotInTheWay()
    {
        // The test above revokes a key that was never presented, so the credential cache was never
        // asked about it. This one takes the path a leaked key really takes — used, then revoked,
        // then used again — with Kyberware:Identity:CredentialCacheSeconds at 0, so the answer does not
        // depend on the cache at all. Caching does not open a window either: the revocation drops the
        // key's cached verifications at once, on this replica and, through Valkey pub/sub, on every
        // other one (CredentialCacheTests.InvalidateKeyTenantAndApp_RemoveMatchingEntriesImmediately).
        Fixture fixture = await SeedAsync(
            "keys-revoked-live",
            asOperator: false,
            configure: settings => settings["Kyberware:Identity:CredentialCacheSeconds"] = "0");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/api-keys", """{"name": "In use", "role": "viewer"}""", Ct);
        using JsonDocument issued = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Guid keyId = issued.RootElement.GetProperty("id").GetGuid();
        ControlCredentials live = ControlCredentials.FromToken(issued.RootElement.GetProperty("secret").GetString()!, fixture.TenantId);

        using HttpResponseMessage before = await live.GetAsync(client, "/api/v1/tenants/me", Ct);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using HttpResponseMessage revoked = await fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + keyId.ToString(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);

        using HttpResponseMessage after = await live.GetAsync(client, "/api/v1/tenants/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [RequiresDockerFact]
    public async Task ApiKeys_ARetryWithTheSameIdempotencyKey_IssuesNothing_AndTheSecretIsStoredNowhere()
    {
        Fixture fixture = await SeedAsync("keys-idempotent", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string idempotencyKey = "issue-" + Guid.NewGuid().ToString("N");
        Dictionary<string, string> headers = new(StringComparer.Ordinal) { ["Idempotency-Key"] = idempotencyKey };
        const string body = """{"name": "Retried", "role": "viewer"}""";

        using HttpResponseMessage first = await fixture.Key.SendRawAsync(client, HttpMethod.Post, "/api/v1/api-keys", body, headers, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using JsonDocument issued = JsonDocument.Parse(await first.Content.ReadAsStringAsync(Ct));
        Guid keyId = issued.RootElement.GetProperty("id").GetGuid();
        string secret = issued.RootElement.GetProperty("secret").GetString()!;
        string secretPart = secret[(secret.LastIndexOf('_') + 1)..];

        // The response kept for the retry window names the key but holds no part of its secret.
        string? stored = await Sql.ScalarAsync<string>(
            Database.DataSource, "SELECT response_body FROM idempotency_records WHERE key = $1", [idempotencyKey], Ct);
        Assert.NotNull(stored);
        Assert.DoesNotContain(secretPart, stored, StringComparison.Ordinal);
        Assert.Contains(keyId.ToString(), stored, StringComparison.Ordinal);

        using HttpResponseMessage retry = await fixture.Key.SendRawAsync(client, HttpMethod.Post, "/api/v1/api-keys", body, headers, Ct);

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        string retryBody = await retry.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(secretPart, retryBody, StringComparison.Ordinal);
        using JsonDocument problem = JsonDocument.Parse(retryBody);
        Assert.Equal(ProblemCodes.IdempotencyConflict, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal("one_time_secret", problem.RootElement.GetProperty("reason").GetString());
        Assert.Equal(keyId, problem.RootElement.GetProperty("issued_id").GetGuid());

        // The retry reached no handler: one key, not two.
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM api_keys WHERE tenant_id = $1 AND name = 'Retried'", [fixture.TenantId], Ct));
    }

    [RequiresDockerTheory]
    [InlineData("""{"name": "   ", "role": "viewer"}""", "name")]
    [InlineData("""{"name": "Bad role", "role": "god"}""", "role")]
    [InlineData("""{"name": "Bad scope", "role": "viewer", "scopes": ["sdk:ingest"]}""", "scopes")]
    [InlineData("""{"name": "Expired", "role": "viewer", "expires_at": "2000-01-01T00:00:00Z"}""", "expires_at")]
    public async Task ApiKeys_WithAnUnusableDescription_IsValidationFailedOnTheField(string body, string field)
    {
        Fixture fixture = await SeedAsync("keys-invalid-" + field, asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.PostRawAsync(client, "/api/v1/api-keys", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), "no error recorded for " + field);
    }

    [RequiresDockerFact]
    public async Task ApiKeys_WithAnExpiryThatHasAnOffset_ExpireAtTheSameInstantInUtc()
    {
        Fixture fixture = await SeedAsync("keys-offset", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client,
            "/api/v1/api-keys",
            """{"name": "Temporary", "role": "viewer", "expires_at": "2099-06-30T23:59:00+02:00"}""",
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument issued = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        Assert.Equal("2099-06-30T21:59:00+00:00", issued.RootElement.GetProperty("expires_at").GetString());

        using HttpResponseMessage listed = await fixture.Key.GetAsync(client, "/api/v1/api-keys", Ct);
        using JsonDocument page = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(Ct));
        JsonElement stored = FindKey(page.RootElement.GetProperty("items"), issued.RootElement.GetProperty("id").GetGuid());
        Assert.Equal("2099-06-30T21:59:00+00:00", stored.GetProperty("expires_at").GetString());
    }

    [RequiresDockerFact]
    public async Task ApiKeys_AnAdminMayListButOnlyAnOwnerMayIssue()
    {
        Fixture fixture = await SeedAsync("keys-roles", asOperator: false);
        ControlCredentials admin = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "admin", Ct);
        ControlCredentials editor = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "editor", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage adminList = await admin.GetAsync(client, "/api/v1/api-keys", Ct);
        Assert.Equal(HttpStatusCode.OK, adminList.StatusCode);

        using HttpResponseMessage adminCreate = await admin.PostRawAsync(client, "/api/v1/api-keys", """{"name": "x", "role": "viewer"}""", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, adminCreate.StatusCode);

        using HttpResponseMessage editorList = await editor.GetAsync(client, "/api/v1/api-keys", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, editorList.StatusCode);

        // The right comes before the parameters: this key does not learn that the name is wrong.
        using HttpResponseMessage editorListWithAWrongName = await editor.GetAsync(client, "/api/v1/api-keys?includeRevoked=true", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, editorListWithAWrongName.StatusCode);

        // An owner issuing an owner key is allowed; nothing can issue a key above its own rank, and
        // the owner rank is the top, so the refusal is exercised through the role catalogue instead.
        using HttpResponseMessage ownerCreate = await fixture.Key.PostRawAsync(client, "/api/v1/api-keys", """{"name": "peer", "role": "owner"}""", Ct);
        Assert.Equal(HttpStatusCode.Created, ownerCreate.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Jwks_IsPublishedWithoutACredential()
    {
        Fixture fixture = await SeedAsync("jwks", asOperator: false);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/.well-known/jwks.json", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/jwk-set+json", response.Content.Headers.ContentType?.MediaType);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(JsonValueKind.Array, document.RootElement.GetProperty("keys").ValueKind);
    }

    /// <summary>Issues an owner key through the API whose only scope is <c>keys:write</c>.</summary>
    private static Task<ControlCredentials> LimitedOwnerKeyAsync(Fixture fixture, HttpClient client) =>
        IssueKeyAsync(fixture, client, "owner", """["keys:write"]""");

    /// <summary>Issues a key through the API.</summary>
    private static async Task<ControlCredentials> IssueKeyAsync(Fixture fixture, HttpClient client, string role, string scopes)
    {
        using HttpResponseMessage created = await fixture.Key.PostRawAsync(
            client, "/api/v1/api-keys", $$"""{"name": "issued", "role": "{{role}}", "scopes": {{scopes}}}""", Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument issued = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));

        return ControlCredentials.FromToken(issued.RootElement.GetProperty("secret").GetString()!, fixture.TenantId);
    }

    /// <summary>The tenant of the instance operator can neither suspend nor delete itself, and it stays active.</summary>
    private async Task AssertTheOwnTenantStaysAsync(Fixture fixture, HttpClient client)
    {
        string path = "/api/v1/tenants/" + fixture.TenantId.ToString();

        using HttpResponseMessage suspended = await fixture.Key.PatchRawAsync(client, path, """{"status": "suspended"}""", Ct);
        using HttpResponseMessage deleted = await fixture.Key.DeleteAsync(client, path, Ct);

        foreach (HttpResponseMessage response in (HttpResponseMessage[])[suspended, deleted])
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(ProblemCodes.WriteConflict, problem.RootElement.GetProperty("type").GetString());
        }

        Assert.EndsWith("|active", await TenantAsync(fixture.TenantId), StringComparison.Ordinal);
    }

    /// <summary>The slug, the name, the consent mode and the status of a tenant as they are stored.</summary>
    private Task<string?> TenantAsync(Guid id) =>
        Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT concat_ws('|', slug, name, consent_mode, status) FROM tenants WHERE id = $1",
            [id],
            Ct);

    /// <summary>
    /// The recorded changes of a tenant in alphabetical order: the tenant whose trail has the entry, and the metadata.
    /// </summary>
    private Task<IReadOnlyList<string>> ChangesOfAsync(Guid id) =>
        Sql.StringsAsync(
            Database.DataSource,
            "SELECT concat_ws(' ', tenant_id, metadata) FROM audit_log WHERE action = 'tenant.updated' AND subject_id = $1 ORDER BY 1",
            [id.ToString()],
            Ct);

    private Task<string?> KeyIdAsync(string name) =>
        Sql.ScalarAsync<string>(Database.DataSource, "SELECT id::text FROM api_keys WHERE name = $1", [name], Ct);

    private static JsonElement FindKey(JsonElement items, Guid id)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.GetProperty("id").GetGuid() == id)
            {
                return item;
            }
        }

        throw new Xunit.Sdk.XunitException("key " + id.ToString() + " is not listed");
    }

    private async Task<Fixture> SeedAsync(
        string name,
        bool asOperator,
        Action<Dictionary<string, string?>>? configure = null)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl(settings =>
        {
            if (asOperator)
            {
                settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString();
            }

            configure?.Invoke(settings);
        });
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);
        return new Fixture(controlHost, key, tenantId);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId);
}
