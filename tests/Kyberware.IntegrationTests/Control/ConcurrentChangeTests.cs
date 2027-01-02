using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.ApiKeys;
using Kyberware.Control.Features.Domains;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Rules that look at other rows before a change, kept while the other rows change at the same moment.
/// </summary>
/// <remarks>
/// The races are made, not hoped for: a second connection holds a lock, every call is started only when the
/// server reports the one before it as waiting, and the lock is released when all of them wait.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class ConcurrentChangeTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>Stops an administrative call after its change, when it stores the audit entry.</summary>
    private const string HoldBackAuditEntries = "LOCK TABLE audit_log IN SHARE ROW EXCLUSIVE MODE";

    private readonly PublishedTxtRecords _dns = new();

    [RequiresDockerFact]
    public async Task TwoOwnerKeysThatRevokeThemselves_LeaveOneOfThem()
    {
        Fixture fixture = await SeedAsync("race-owner-keys");
        ControlCredentials other = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "owner", Ct);
        IReadOnlyList<string> ids = await Sql.StringsAsync(Database.DataSource, "SELECT id::text FROM api_keys ORDER BY created_at", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        // Both keys are verified before the race. The first use of a key updates its row, and that alone
        // would make the second call wait, long before it comes to the rule.
        foreach (ControlCredentials key in new[] { fixture.Key, other })
        {
            using HttpResponseMessage response = await key.GetAsync(client, "/api/v1/tenants/me", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + ids[0], Ct),
            () => other.DeleteAsync(client, "/api/v1/api-keys/" + ids[1], Ct));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers);
        Assert.Equal(
            [ids[1]],
            await Sql.StringsAsync(Database.DataSource, "SELECT id::text FROM api_keys WHERE revoked_at IS NULL", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task AKeyThatTwoSignedInOwnersRevoke_IsRevokedAndRecordedOnce()
    {
        // It is also the tenant's only key. An owner who signs in needs none, so the rule for the last key
        // does not apply.
        Fixture fixture = await SeedAsync("race-signed-in");
        Guid id = await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT id FROM api_keys", cancellationToken: Ct);

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => RevokeAsSignedInOwnerAsync(fixture, id),
            () => RevokeAsSignedInOwnerAsync(fixture, id));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], answers);
        Assert.Equal(1L, await EntriesAsync("api_key.revoked"));
    }

    /// <summary>
    /// The entry of a change is the only trace of the consent mode that applied before. An entry with a wrong old value
    /// would hide a consent mode that applied for a while.
    /// </summary>
    /// <param name="first">Who tightens the consent mode.</param>
    /// <param name="second">Who widens it, before the first change is committed.</param>
    [RequiresDockerTheory]
    [InlineData("the tenant", "the operator")]
    [InlineData("the operator", "the tenant")]
    [InlineData("the operator", "the operator")]
    public async Task TwoChangesOfTheConsentMode_EachRecordTheValueTheyReplaced(string first, string second)
    {
        Fixture fixture = await SeedAsync("race-consent");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => ChangeAsync(first, "off"),
            () => ChangeAsync(second, "full"));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], answers);

        // In alphabetical order: the two values make a chain, and the clock of a test machine can step back.
        Assert.Equal(
            ["aggregate_only to off", "off to full"],
            await Sql.StringsAsync(
                Database.DataSource,
                """
                SELECT concat_ws(' to ', metadata->>'consent_mode_from', metadata->>'consent_mode_to')
                FROM audit_log
                WHERE action = 'tenant.updated'
                ORDER BY 1
                """,
                cancellationToken: Ct));

        // The tenant is the operator of this host, so both routes change the same row.
        Task<HttpResponseMessage> ChangeAsync(string who, string mode) => fixture.Key.PatchRawAsync(
            client,
            "/api/v1/tenants/" + (who == "the tenant" ? "me" : fixture.TenantId.ToString()),
            $$"""{"consent_mode": "{{mode}}"}""",
            Ct);
    }

    [RequiresDockerFact]
    public async Task ATenantThatIsBeingChanged_StillGetsNewLinks()
    {
        // Every new link refers to the row of its tenant. With a stronger lock on this row the insert would wait for the
        // change, which waits for this transaction. The timeout then ends the insert, before PostgreSQL finds the
        // deadlock and ends the change instead.
        Fixture fixture = await SeedAsync("race-new-link");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            "SET LOCAL lock_timeout = '300ms'; " + HoldBackAuditEntries,
            "INSERT INTO links (id, tenant_id, domain_id, slug, target_url) SELECT 1, tenant_id, id, 'late', 'https://example.com/' FROM domains",
            [],
            () => fixture.Key.PatchRawAsync(client, "/api/v1/tenants/me", """{"name": "Renamed"}""", Ct));

        Assert.Equal([HttpStatusCode.OK], answers);
    }

    [RequiresDockerFact]
    public async Task ALinkThatIsDeletedTwice_IsDeletedAndRecordedOnce()
    {
        Fixture fixture = await SeedAsync("race-deleted-twice");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => DeleteLinkAsync(fixture, client),
            () => DeleteLinkAsync(fixture, client));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], answers);
        Assert.Equal(1L, await EntriesAsync("link.deleted"));
    }

    [RequiresDockerFact]
    public async Task ALinkQuarantinedWhileItIsDeleted_Stays()
    {
        Fixture fixture = await SeedAsync("race-quarantined");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            "UPDATE links SET quarantined_at = now() WHERE tenant_id = $1 AND id = $2",
            [fixture.TenantId, fixture.LinkId],
            () => DeleteLinkAsync(fixture, client));

        Assert.Equal([HttpStatusCode.Conflict], answers);
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links WHERE id = $1", [fixture.LinkId], Ct));
        Assert.Equal(0L, await EntriesAsync("link.deleted"));
    }

    [RequiresDockerFact]
    public async Task ALinkThatIsReportedWhileItIsDeleted_StaysWithItsReport()
    {
        Fixture fixture = await SeedAsync("race-report");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            "INSERT INTO abuse_reports (link_id, tenant_id, reason) VALUES ($1, $2, 'phishing')",
            [fixture.LinkId, fixture.TenantId],
            () => DeleteLinkAsync(fixture, client));

        Assert.Equal([HttpStatusCode.Conflict], answers);
        Assert.Equal(["new"], await ReportsAsync());
    }

    [RequiresDockerFact]
    public async Task ALinkWhoseReportIsReopenedWhileItIsDeleted_StaysWithItsReport()
    {
        Fixture fixture = await SeedAsync("race-reopened");
        using HttpClient client = fixture.Host.CreateDirectClient();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason, status) VALUES ($1, $2, 'phishing', 'rejected')",
            [fixture.LinkId, fixture.TenantId],
            Ct);

        HttpStatusCode[] answers = await BehindAsync(
            "UPDATE abuse_reports SET status = 'confirmed'",
            [],
            () => DeleteLinkAsync(fixture, client));

        Assert.Equal([HttpStatusCode.Conflict], answers);
        Assert.Equal(["confirmed"], await ReportsAsync());
    }

    [RequiresDockerFact]
    public async Task AReportAboutALinkThatIsBeingDeleted_IsAcknowledgedLikeAnyOther()
    {
        Fixture fixture = await SeedAsync("race-deleted");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => DeleteLinkAsync(fixture, client),
            () => client.PostAsync(
                new Uri("/abuse-reports", UriKind.Relative),
                new StringContent(
                    $$"""{"url": "https://{{fixture.DomainHost}}/raced", "reason": "phishing"}""",
                    Encoding.UTF8,
                    "application/json"),
                Ct));

        // The form never says whether the link exists, so a link that is gone is no error either.
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Accepted], answers);
        Assert.Empty(await ReportsAsync());
    }

    [RequiresDockerFact]
    public async Task AReportThatIsDecidedWhileItsLinkIsDeleted_IsNotFound()
    {
        Fixture fixture = await SeedAsync("race-decided");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid reportId = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason, status) VALUES ($1, $2, 'phishing', 'rejected') RETURNING id",
            [fixture.LinkId, fixture.TenantId],
            Ct);

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => DeleteLinkAsync(fixture, client),
            () => fixture.Key.PostRawAsync(
                client,
                "/api/v1/admin/abuse-reports/" + reportId.ToString() + "/decision",
                """{"status": "confirmed", "resolution_note": "The complaint was repeated."}""",
                Ct));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], answers);
        Assert.Empty(await ReportsAsync());
    }

    [RequiresDockerTheory]
    [InlineData(
        "INSERT INTO links (id, tenant_id, domain_id, slug, target_url) VALUES (1, $1, $2, 'late', 'https://example.com/')",
        false,
        HttpStatusCode.Conflict)]
    [InlineData(
        "INSERT INTO links (id, tenant_id, domain_id, slug, target_url) VALUES (1, $1, $2, 'late', 'https://example.com/')",
        true,
        HttpStatusCode.Created)]
    [InlineData(
        "UPDATE domains SET is_active = true, ownership_verified_at = now() WHERE tenant_id = $1 AND id = $2",
        true,
        HttpStatusCode.Conflict)]
    public async Task AClaimThatChangesWhileItsHostIsTaken_IsJudgedByItsLastState(
        string change,
        bool proven,
        HttpStatusCode answer)
    {
        Fixture fixture = await SeedAsync("race-takeover");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid squatter = await TestSeed.TenantAsync(Database, "race-takeover-squatter", cancellationToken: Ct);
        string host = TestSeed.UniqueHost("race-takeover-claimed");
        Guid claim = await TestSeed.DomainAsync(Database, squatter, host, isActive: false, cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE domains SET created_at = now() - interval '2 days' WHERE id = $1", [claim], Ct);

        if (proven)
        {
            _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        }

        // The lock holds up only the takeover. The registration that comes before it would already wait for an update
        // of the claim, and the takeover would then begin after the race.
        HttpStatusCode[] answers = await BehindAsync(
            "SELECT 1 FROM domains WHERE tenant_id = $1 AND id = $2 FOR KEY SHARE",
            change,
            [squatter, claim],
            () => fixture.Key.PostRawAsync(client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct));

        Assert.Equal([answer], answers);
        Assert.Equal(
            answer == HttpStatusCode.Created ? fixture.TenantId : squatter,
            await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT tenant_id FROM domains WHERE host = $1::citext", [host], Ct));
    }

    [RequiresDockerFact]
    public async Task TwoTenantsThatProveTheSameHost_GetItOneTime()
    {
        Fixture fixture = await SeedAsync("race-two-owners");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid squatter = await TestSeed.TenantAsync(Database, "race-two-owners-squatter", cancellationToken: Ct);
        Guid second = await TestSeed.TenantAsync(Database, "race-two-owners-second", cancellationToken: Ct);
        ControlCredentials secondKey = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, second, "owner", Ct);
        string host = TestSeed.UniqueHost("race-two-owners-host");
        Guid claim = await TestSeed.DomainAsync(Database, squatter, host, cancellationToken: Ct);
        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        _ = _dns.Publish(fixture.Host.Services, second, host);

        HttpStatusCode[] answers = await BehindAsync(
            "SELECT 1 FROM domains WHERE tenant_id = $1 AND id = $2 FOR KEY SHARE",
            null,
            [squatter, claim],
            () => fixture.Key.PostRawAsync(client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct),
            () => secondKey.PostRawAsync(client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], answers.Order());
        Assert.Equal(
            answers[0] == HttpStatusCode.Created ? fixture.TenantId : second,
            await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT tenant_id FROM domains WHERE host = $1::citext", [host], Ct));
        Assert.Equal(1L, await EntriesAsync("domain.updated"));
    }

    /// <summary>The holder cannot keep the host with a flood of requests, and no request ends with an error of the server.</summary>
    [RequiresDockerFact]
    public async Task AHolderThatUsesItsDomain_WhileTheOwnerTakesTheHost_LosesItOneTime()
    {
        Fixture fixture = await SeedAsync("race-busy");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid holder = await TestSeed.TenantAsync(Database, "race-busy-holder", cancellationToken: Ct);
        ControlCredentials holderKey = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, holder, "owner", Ct);
        string host = TestSeed.UniqueHost("race-busy-host");
        Guid claim = await TestSeed.DomainAsync(Database, holder, host, cancellationToken: Ct);
        _ = _dns.Publish(fixture.Host.Services, fixture.TenantId, host);
        string path = "/api/v1/domains/" + claim.ToString();

        List<Task<HttpResponseMessage>> takeovers = [];
        List<Task<HttpResponseMessage>> uses = [];
        for (int i = 0; i < 10; i++)
        {
            takeovers.Add(fixture.Key.PostRawAsync(client, "/api/v1/domains", $$"""{"host": "{{host}}"}""", Ct));
            uses.Add(holderKey.PatchRawAsync(client, path, """{"is_default": true, "is_active": true}""", Ct));
            uses.Add(holderKey.SendRawAsync(client, HttpMethod.Post, path + "/verify-ownership", null, null, Ct));
            uses.Add(holderKey.PostRawAsync(
                client, "/api/v1/links", $$"""{"domain_id": "{{claim}}", "slug": "busy-{{i}}", "target_url": "https://1.1.1.1/"}""", Ct));
        }

        HttpResponseMessage[] taken = await Task.WhenAll(takeovers);
        HttpResponseMessage[] used = await Task.WhenAll(uses);

        Assert.Single(taken, static answer => answer.StatusCode == HttpStatusCode.Created);
        Assert.Equal(9, taken.Count(static answer => answer.StatusCode == HttpStatusCode.Conflict));
        Assert.DoesNotContain(used, static answer => answer.StatusCode >= HttpStatusCode.InternalServerError);
        Assert.Equal(
            fixture.TenantId,
            await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT tenant_id FROM domains WHERE host = $1::citext", [host], Ct));
        Assert.Equal(
            "false",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT is_active::text FROM domains WHERE id = $1", [claim], Ct));

        foreach (HttpResponseMessage answer in taken.Concat(used))
        {
            answer.Dispose();
        }
    }

    [RequiresDockerFact]
    public async Task ADomainThatIsVerifiedWhileItIsChanged_KeepsBothChanges()
    {
        Fixture fixture = await SeedAsync("race-verified");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid domain = await TestSeed.DomainAsync(
            Database, fixture.TenantId, TestSeed.UniqueHost("race-verified-late"), isActive: false, cancellationToken: Ct);

        HttpStatusCode[] answers = await BehindAsync(
            "SELECT 1 FROM domains WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
            "UPDATE domains SET is_active = true, ownership_verified_at = now() WHERE tenant_id = $1 AND id = $2",
            [fixture.TenantId, domain],
            () => fixture.Key.PatchRawAsync(
                client, "/api/v1/domains/" + domain.ToString(), """{"consent_mode_override": "off"}""", Ct));

        Assert.Equal([HttpStatusCode.OK], answers);
        Assert.Equal(
            "off true true",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT concat_ws(' ', consent_mode_override, is_active::text, (ownership_verified_at IS NOT NULL)::text) FROM domains WHERE id = $1",
                [domain],
                Ct));
    }

    [RequiresDockerFact]
    public async Task TwoChangesOfACampaign_AreBothStored()
    {
        // All values of a campaign are in one column, so the later change writes the members of the earlier one again.
        Fixture fixture = await SeedAsync("race-campaign");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid campaign = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            """INSERT INTO campaigns (tenant_id, name, utm) VALUES ($1, 'Raced', '{"utm": {}, "tags": ["old"]}') RETURNING id""",
            [fixture.TenantId],
            Ct);

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => ChangeAsync("""{"target_url": "https://example.com/first"}"""),
            () => ChangeAsync("""{"tags": ["second"]}"""));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], answers);
        Assert.Equal(
            """https://example.com/first ["second"]""",
            await Sql.ScalarAsync<string>(
                Database.DataSource, "SELECT concat_ws(' ', utm->>'target_url', utm->'tags') FROM campaigns", cancellationToken: Ct));

        Task<HttpResponseMessage> ChangeAsync(string body) =>
            fixture.Key.PatchRawAsync(client, "/api/v1/campaigns/" + campaign.ToString(), body, Ct);
    }

    [RequiresDockerFact]
    public async Task TwoChangesOfAnApplication_AreBothStored()
    {
        Fixture fixture = await SeedAsync("race-app");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid app = await TestSeed.AppAsync(Database, fixture.TenantId, domainId: null, "android", "com.example.raced", cancellationToken: Ct);

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => ChangeAsync("""{"store_id": "first"}"""),
            () => ChangeAsync("""{"custom_scheme": "second"}"""));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], answers);
        Assert.Equal(
            "first second",
            await Sql.ScalarAsync<string>(
                Database.DataSource, "SELECT concat_ws(' ', store_id, custom_scheme) FROM apps", cancellationToken: Ct));

        Task<HttpResponseMessage> ChangeAsync(string body) =>
            fixture.Key.PatchRawAsync(client, "/api/v1/apps/" + app.ToString(), body, Ct);
    }

    [RequiresDockerFact]
    public async Task TwoListsOfDomainsForAnApplication_AreStoredOneAfterTheOther()
    {
        Fixture fixture = await SeedAsync("race-app-domains");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid first = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("race-app-first"), cancellationToken: Ct);
        Guid second = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("race-app-second"), cancellationToken: Ct);
        Guid app = await TestSeed.AppAsync(Database, fixture.TenantId, first, "android", "com.example.raced", cancellationToken: Ct);

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => ChangeAsync($$"""{"domain_ids": ["{{second}}"]}"""),
            () => ChangeAsync("""{"domain_ids": []}"""));

        // The later request compares its list with the one that the first request stored. Otherwise the second domain stays, and
        // its association file names an application that should not have a domain anymore.
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], answers);
        Assert.Equal(
            0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM app_domains", cancellationToken: Ct));

        Task<HttpResponseMessage> ChangeAsync(string body) =>
            fixture.Key.PatchRawAsync(client, "/api/v1/apps/" + app.ToString(), body, Ct);
    }

    /// <summary>One of the two requests is permitted. Both of them would exceed the limit of the domain.</summary>
    [RequiresDockerTheory]
    [InlineData("POST", "POST")]
    [InlineData("POST", "PATCH")]
    [InlineData("PATCH", "PATCH")]
    public async Task TwoApplicationsForTheLastPlaceOfADomain_KeepTheLimit(string first, string second)
    {
        Fixture fixture = await SeedAsync("race-last-place");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid domain = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("race-last-place-full"), cancellationToken: Ct);
        _ = await TestSeed.AppsAsync(Database, fixture.TenantId, domain, AppRepository.MaxAppsPerDomain - 1, Ct);
        Guid[] unpaired =
        [
            await TestSeed.AppAsync(Database, fixture.TenantId, null, "android", "com.example.raced1", cancellationToken: Ct),
            await TestSeed.AppAsync(Database, fixture.TenantId, null, "android", "com.example.raced2", cancellationToken: Ct),
        ];

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => PairAsync(first, 0),
            () => PairAsync(second, 1));

        Assert.Equal([first == "POST" ? HttpStatusCode.Created : HttpStatusCode.OK, HttpStatusCode.Conflict], answers);
        Assert.Equal(
            (long)AppRepository.MaxAppsPerDomain,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM app_domains", cancellationToken: Ct));
        Assert.Equal(1L, await EntriesAsync("app.created") + await EntriesAsync("app.updated"));

        Task<HttpResponseMessage> PairAsync(string method, int number) => method == "POST"
            ? fixture.Key.PostRawAsync(
                client,
                "/api/v1/apps",
                $$"""{"platform": "android", "bundle_id": "com.example.new{{number}}", "domain_ids": ["{{domain}}"]}""",
                Ct)
            : fixture.Key.PatchRawAsync(client, "/api/v1/apps/" + unpaired[number].ToString(), $$"""{"domain_ids": ["{{domain}}"]}""", Ct);
    }

    /// <summary>
    /// The pairs of a domain go with it. An application that gets or loses this domain at the same moment is stored as if the domain
    /// went a moment later.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("a new application gets it", HttpStatusCode.Created)]
    [InlineData("an application gets it", HttpStatusCode.OK)]
    [InlineData("an application gives it up", HttpStatusCode.OK)]
    public async Task ADomainThatIsDeletedWhileAnApplicationChanges_IsNoError(string change, HttpStatusCode answer)
    {
        Fixture fixture = await SeedAsync("race-paired");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid domain = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("race-paired-gone"), cancellationToken: Ct);
        Guid app = await TestSeed.AppAsync(
            Database,
            fixture.TenantId,
            change == "an application gives it up" ? domain : null,
            "android",
            "com.example.raced",
            cancellationToken: Ct);
        string body = string.Empty;

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => fixture.Key.DeleteAsync(client, "/api/v1/domains/" + domain.ToString(), Ct),
            async () =>
            {
                HttpResponseMessage response = change switch
                {
                    "a new application gets it" => await fixture.Key.PostRawAsync(
                        client,
                        "/api/v1/apps",
                        $$"""{"platform": "android", "bundle_id": "com.example.late", "domain_ids": ["{{domain}}"]}""",
                        Ct),
                    "an application gets it" => await ChangeAsync($$"""{"domain_ids": ["{{domain}}"]}"""),
                    _ => await ChangeAsync("""{"domain_ids": []}"""),
                };
                body = await response.Content.ReadAsStringAsync(Ct);

                return response;
            });

        Assert.Equal([HttpStatusCode.NoContent, answer], answers);
        Assert.Contains("\"domain_ids\":[]", body, StringComparison.Ordinal);
        Assert.Equal(
            0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM app_domains", cancellationToken: Ct));

        Task<HttpResponseMessage> ChangeAsync(string members) =>
            fixture.Key.PatchRawAsync(client, "/api/v1/apps/" + app.ToString(), members, Ct);
    }

    [RequiresDockerFact]
    public async Task ALinkForADomainThatIsBeingDeleted_IsRefusedAsForAnUnknownDomain()
    {
        Fixture fixture = await SeedAsync("race-link-domain");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid domain = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("race-link-domain-gone"), cancellationToken: Ct);
        string refusal = string.Empty;

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => fixture.Key.DeleteAsync(client, "/api/v1/domains/" + domain.ToString(), Ct),
            async () =>
            {
                HttpResponseMessage response = await fixture.Key.PostRawAsync(
                    client, "/api/v1/links", $$"""{"domain_id": "{{domain}}", "target_url": "https://example.com/"}""", Ct);
                refusal = await response.Content.ReadAsStringAsync(Ct);

                return response;
            });

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.BadRequest], answers);
        Assert.Contains("\"errors\":{\"domain_id\":", refusal, StringComparison.Ordinal);
    }

    [RequiresDockerTheory]
    [InlineData("campaigns", "campaign.deleted")]
    [InlineData("apps", "app.deleted")]
    [InlineData("domains", "domain.deleted")]
    public async Task WhatIsDeletedTwice_IsDeletedAndRecordedOnce(string resource, string action)
    {
        Fixture fixture = await SeedAsync("race-twice");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid id = resource switch
        {
            "campaigns" => await Sql.ScalarAsync<Guid>(
                Database.DataSource,
                "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Raced') RETURNING id",
                [fixture.TenantId],
                Ct),
            "apps" => await TestSeed.AppAsync(
                Database, fixture.TenantId, domainId: null, "android", "com.example.raced", cancellationToken: Ct),
            _ => await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost("race-twice-gone"), cancellationToken: Ct),
        };

        HttpStatusCode[] answers = await BehindAsync(HoldBackAuditEntries, [], DeleteAsync, DeleteAsync);

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], answers);
        Assert.Equal(1L, await EntriesAsync(action));

        Task<HttpResponseMessage> DeleteAsync() => fixture.Key.DeleteAsync(client, $"/api/v1/{resource}/{id}", Ct);
    }

    [RequiresDockerFact]
    public async Task TwoWebhooksRegisteredAtTheSameMoment_KeepTheLimit()
    {
        Fixture fixture = await SeedAsync(
            "race-webhooks",
            settings =>
            {
                settings["Kyberware:Webhooks:MaxSubscriptionsPerTenant"] = "1";

                // The race needs no destination that DNS knows.
                settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true";
            });
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            RegisterAsync,
            RegisterAsync);

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], answers);
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM webhook_subscriptions WHERE is_active", cancellationToken: Ct));
        Assert.Equal(1L, await EntriesAsync("webhook.created"));

        Task<HttpResponseMessage> RegisterAsync() =>
            fixture.Key.PostRawAsync(
                client,
                "/api/v1/webhooks",
                """{"url": "http://127.0.0.1/hooks", "event_types": ["link.quarantined"]}""",
                Ct);
    }

    [RequiresDockerFact]
    public async Task TwoTenantsWithOneSlugAtTheSameMoment_TheSecondIsRefused()
    {
        Fixture fixture = await SeedAsync("race-slugs");
        using HttpClient client = fixture.Host.CreateDirectClient();
        string refusal = string.Empty;

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            ProvisionAsync,
            async () =>
            {
                HttpResponseMessage response = await ProvisionAsync();
                refusal = await response.Content.ReadAsStringAsync(Ct);

                return response;
            });

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], answers);
        Assert.Contains(ProblemCodes.Base + "tenant-slug-taken", refusal, StringComparison.Ordinal);
        Assert.Equal(1L, await EntriesAsync("tenant.created"));

        Task<HttpResponseMessage> ProvisionAsync() =>
            fixture.Key.PostRawAsync(client, "/api/v1/tenants", """{"slug": "raced-slug", "name": "Raced"}""", Ct);
    }

    /// <summary>
    /// Runs a statement in a transaction of its own, starts the calls in turn behind it, and commits the
    /// statement when all of them wait for a lock.
    /// </summary>
    /// <returns>The status of every call, in the order of the calls.</returns>
    private Task<HttpStatusCode[]> BehindAsync(
        string statement,
        object[] parameters,
        params Func<Task<HttpResponseMessage>>[] calls) =>
        BehindAsync(statement, whileTheyWait: null, parameters, calls);

    /// <summary>Does the same, and runs a second statement in the transaction while the calls wait.</summary>
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The statements are the literals of this class; the values are parameters.")]
    private async Task<HttpStatusCode[]> BehindAsync(
        string statement,
        string? whileTheyWait,
        object[] parameters,
        params Func<Task<HttpResponseMessage>>[] calls)
    {
        await using NpgsqlConnection connection = await Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(Ct);

        await ExecuteAsync(statement);

        List<Task<HttpResponseMessage>> started = [];

        foreach (Func<Task<HttpResponseMessage>> call in calls)
        {
            started.Add(call());

            // The first call can also be the first one that its host answers at all, and on a busy machine
            // that alone takes longer than the default deadline.
            await Eventually.TrueAsync(
                async () => await WaitingAsync() == started.Count,
                string.Create(CultureInfo.InvariantCulture, $"call {started.Count} to wait for a lock"),
                Ct,
                TimeSpan.FromMinutes(1));
        }

        if (whileTheyWait is not null)
        {
            await ExecuteAsync(whileTheyWait);
        }

        await transaction.CommitAsync(Ct);

        List<HttpStatusCode> answers = [];

        foreach (Task<HttpResponseMessage> call in started)
        {
            using HttpResponseMessage response = await call;
            answers.Add(response.StatusCode);
        }

        return [.. answers];

        async Task ExecuteAsync(string sql)
        {
            await using NpgsqlCommand command = new(sql, connection, transaction);

            foreach (object parameter in parameters)
            {
                _ = command.Parameters.Add(new NpgsqlParameter { Value = parameter });
            }

            _ = await command.ExecuteNonQueryAsync(Ct);
        }
    }

    private Task<long> WaitingAsync() =>
        Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            cancellationToken: Ct);

    private Task<long> EntriesAsync(string action) =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log WHERE action = $1", [action], Ct);

    private Task<IReadOnlyList<string>> ReportsAsync() =>
        Sql.StringsAsync(Database.DataSource, "SELECT status FROM abuse_reports", cancellationToken: Ct);

    private static Task<HttpResponseMessage> DeleteLinkAsync(Fixture fixture, HttpClient client) =>
        fixture.Key.DeleteAsync(
            client,
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/links/{fixture.LinkId}"),
            Ct);

    /// <summary>Calls the endpoint as an owner who signed in. The test hosts have no identity provider.</summary>
    private static async Task<HttpResponseMessage> RevokeAsSignedInOwnerAsync(Fixture fixture, Guid keyId)
    {
        await using AsyncServiceScope scope = fixture.Host.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        using IDisposable tenant = services.GetRequiredService<ITenantContext>().BeginScope(fixture.TenantId);
        DefaultHttpContext http = new()
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(KyberwareClaimTypes.TenantId, fixture.TenantId.ToString()),
                    new Claim(KyberwareClaimTypes.ActorId, Guid.NewGuid().ToString()),
                    new Claim(KyberwareClaimTypes.ActorType, KyberwareCaller.UserActor),
                    new Claim(KyberwareClaimTypes.Role, KyberwareRoles.Owner),
                ],
                "Test")),
        };

        IResult result = await ManageApiKeys.RevokeAsync(
            keyId,
            http,
            services.GetRequiredService<ApiKeyRepository>(),
            services.GetRequiredService<AuditLogWriter>(),
            services.GetRequiredService<KyberwareCredentialCache>(),
            services.GetRequiredService<TimeProvider>(),
            Ct);

        return new HttpResponseMessage((HttpStatusCode)Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value);
    }

    private async Task<Fixture> SeedAsync(string name, Action<Dictionary<string, string?>>? configure = null)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "raced", "https://example.com/", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl(
            settings =>
            {
                settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString();
                settings["Kyberware:Control:RequireDomainOwnershipVerification"] = "true";
                configure?.Invoke(settings);
            },
            replaceServices: services => services.AddSingleton<IDnsTxtResolver>(_dns));
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);

        return new Fixture(controlHost, key, tenantId, linkId, host);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        long LinkId,
        string DomainHost);
}
