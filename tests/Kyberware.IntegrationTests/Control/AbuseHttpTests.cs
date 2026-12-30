using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;

using Microsoft.Extensions.DependencyInjection;

using StackExchange.Redis;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The notice-and-action path through HTTP against a real PostgreSQL (DSA art. 16): anyone may
/// report a short URL without a credential, the reporter's address is kept
/// only as a hash, a report for a URL that is not one of ours is accepted without becoming an
/// oracle, the tenant sees only its own reports, the instance operator triages every report with
/// a statement of reasons, and quarantine withdraws a link from service as a versioned change
/// with a webhook in the outbox.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class AbuseHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task Report_AShortUrl_IsAcceptedWithoutACredential_AndKeepsOnlyAHashOfTheReporter()
    {
        Fixture fixture = await SeedAsync("abuse-report");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "reported", "https://example.com/", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await ReportAsync(
            client,
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""
                  {
                    "url": "https://{{fixture.DomainHost}}/reported",
                    "reason": "Phishing",
                    "details": "Imitates a bank login page.",
                    "reporter_email": "Someone@Example.com"
                  }
                  """));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Guid reportId = document.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("new", document.RootElement.GetProperty("status").GetString());

        Assert.Equal(
            "phishing",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT reason FROM abuse_reports WHERE id = $1", [reportId], Ct));
        Assert.Equal(
            linkId,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT link_id FROM abuse_reports WHERE id = $1", [reportId], Ct));
        Assert.Equal(
            fixture.TenantId,
            await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT tenant_id FROM abuse_reports WHERE id = $1", [reportId], Ct));

        // A hash, never the address: nothing in the row can be read back as an e-mail.
        Assert.True(
            await Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT reporter_email_hash IS NOT NULL AND octet_length(reporter_email_hash) >= 32 FROM abuse_reports WHERE id = $1",
                [reportId],
                Ct));
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM abuse_reports WHERE id = $1 AND position('example.com' in encode(reporter_email_hash, 'escape')) > 0",
                [reportId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Report_AUrlThatIsNotOneOfOurLinks_IsAcceptedIdenticallyAndStoresNothing()
    {
        // The public form must not tell an attacker which slugs exist: an unknown URL gets the
        // same 202 and the same shape of body as a known one, and no row.
        Fixture fixture = await SeedAsync("abuse-unknown");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await ReportAsync(
            client,
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"url": "https://{{fixture.DomainHost}}/nothinghere", "reason": "spam"}"""));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("new", document.RootElement.GetProperty("status").GetString());
        Assert.NotEqual(Guid.Empty, document.RootElement.GetProperty("id").GetGuid());

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM abuse_reports WHERE tenant_id = $1", [fixture.TenantId], Ct));
    }

    /// <summary>
    /// The identifier has a time inside. It and <c>created_at</c> come from one reading of the clock for each slug, and no answer
    /// leaves before the minimum time. Each reading of this clock gives a later time.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("reported", 1)]
    [InlineData("switched-off", 1)]
    [InlineData("nothinghere", 0)]
    public async Task TheAnswer_DoesNotTellWhetherTheLinkExists(string slug, long stored)
    {
        EagerClock clock = new();
        Fixture fixture = await SeedAsync("abuse-same-answer", clock: clock);
        _ = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "reported", "https://example.com/", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, fixture.TenantId, fixture.DomainId, "switched-off", "https://example.com/", isActive: false, cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        clock.Waits.Clear();

        using HttpResponseMessage response = await ReportAsync(
            client, $$"""{"url": "https://{{fixture.DomainHost}}/{{slug}}", "reason": "spam"}""");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Guid id = document.RootElement.GetProperty("id").GetGuid();
        DateTimeOffset createdAt = document.RootElement.GetProperty("created_at").GetDateTimeOffset();
        Assert.Equal(createdAt.ToUnixTimeMilliseconds(), Convert.ToInt64(id.ToString("N")[..12], 16));
        Assert.Contains(clock.Waits, static wait => wait > TimeSpan.Zero && wait <= SubmitAbuseReport.TimeOfAnAnswer);

        Assert.Equal(
            stored,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM abuse_reports WHERE id = $1 AND created_at = $2", [id, createdAt.UtcDateTime], Ct));
        Assert.Equal(stored, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM abuse_reports", cancellationToken: Ct));
    }

    [RequiresDockerTheory]
    [InlineData("""{"url": "", "reason": "spam"}""", "url")]
    [InlineData("""{"url": "https://example.com/x", "reason": "because"}""", "reason")]
    public async Task Report_WithAnUnusableDescription_IsValidationFailedOnTheField(string body, string field)
    {
        Fixture fixture = await SeedAsync("abuse-invalid-" + field);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await ReportAsync(client, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), "no error recorded for " + field);
    }

    /// <summary>
    /// PostgreSQL cannot store U+0000, and it sees only the report about a link that exists. Its refusal would tell which
    /// links exist.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("reported")]
    [InlineData("nothinghere")]
    public async Task Report_WithTheCharacterZero_GetsTheSameAnswerForEachSlug(string slug)
    {
        Fixture fixture = await SeedAsync("abuse-zero");
        _ = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "reported", "https://example.com/", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await ReportAsync(
            client, $$"""{"url": "https://{{fixture.DomainHost}}/{{slug}}", "reason": "spam", "details": "a\u0000b"}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty("details", out _));
    }

    [RequiresDockerFact]
    public async Task TenantList_ShowsOnlyReportsAgainstTheTenantsOwnLinks_AndFiltersByStatus()
    {
        Fixture fixture = await SeedAsync("abuse-tenant-list");
        long mine = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "mine", "https://example.com/", cancellationToken: Ct);
        Guid otherTenant = await TestSeed.TenantAsync(Database, "abuse-tenant-list-other", cancellationToken: Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("abuse-tenant-list-other"), cancellationToken: Ct);
        long theirs = await TestSeed.LinkAsync(Database, otherTenant, otherDomain, "theirs", "https://example.com/", cancellationToken: Ct);
        Guid myReport = await SeedReportAsync(mine, fixture.TenantId, "spam", "new");
        Guid rejected = await SeedReportAsync(mine, fixture.TenantId, "malware", "rejected");
        _ = await SeedReportAsync(theirs, otherTenant, "phishing", "new");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage all = await fixture.Key.GetAsync(client, "/api/v1/abuse-reports", Ct);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        using JsonDocument page = JsonDocument.Parse(await all.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, page.RootElement.GetProperty("items").GetArrayLength());
        Assert.All(page.RootElement.GetProperty("items").EnumerateArray(), item => Assert.Equal(fixture.TenantId, item.GetProperty("tenant_id").GetGuid()));

        using HttpResponseMessage fresh = await fixture.Key.GetAsync(client, "/api/v1/abuse-reports?status=new", Ct);
        using JsonDocument filtered = JsonDocument.Parse(await fresh.Content.ReadAsStringAsync(Ct));
        JsonElement only = Assert.Single(filtered.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(myReport, only.GetProperty("id").GetGuid());
        Assert.Equal(mine.ToString(CultureInfo.InvariantCulture), only.GetProperty("link_id").GetString());
        Assert.False(only.GetProperty("has_reporter_contact").GetBoolean());

        // The filter accepts capital letters, so it must also find the reports.
        foreach ((string status, Guid report) in new[] { ("REJECTED", rejected), ("New", myReport) })
        {
            using HttpResponseMessage capital = await fixture.Key.GetAsync(client, "/api/v1/abuse-reports?status=" + status, Ct);
            using JsonDocument found = JsonDocument.Parse(await capital.Content.ReadAsStringAsync(Ct));
            Assert.Equal(report, Assert.Single(found.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        }

        using HttpResponseMessage badStatus = await fixture.Key.GetAsync(client, "/api/v1/abuse-reports?status=whatever", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Triage_IsForTheInstanceOperator_SeesEveryTenant_AndDecidesWithReasons()
    {
        Fixture fixture = await SeedAsync("abuse-triage", asOperator: true);
        long mine = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "mine", "https://example.com/", cancellationToken: Ct);
        Guid otherTenant = await TestSeed.TenantAsync(Database, "abuse-triage-other", cancellationToken: Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("abuse-triage-other"), cancellationToken: Ct);
        long theirs = await TestSeed.LinkAsync(Database, otherTenant, otherDomain, "theirs", "https://example.com/", cancellationToken: Ct);
        _ = await SeedReportAsync(mine, fixture.TenantId, "spam", "new");
        Guid theirReport = await SeedReportAsync(theirs, otherTenant, "phishing", "new");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage queue = await fixture.Key.GetAsync(client, "/api/v1/admin/abuse-reports?status=new", Ct);
        Assert.Equal(HttpStatusCode.OK, queue.StatusCode);
        using JsonDocument page = JsonDocument.Parse(await queue.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, page.RootElement.GetProperty("items").GetArrayLength());

        string decisionPath = "/api/v1/admin/abuse-reports/" + theirReport.ToString() + "/decision";

        using HttpResponseMessage noReasons = await fixture.Key.PostRawAsync(client, decisionPath, """{"status": "confirmed"}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noReasons.StatusCode);

        using HttpResponseMessage badStatus = await fixture.Key.PostRawAsync(client, decisionPath, """{"status": "new", "resolution_note": "x"}""", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);

        using HttpResponseMessage decided = await fixture.Key.PostRawAsync(
            client, decisionPath, """{"status": "Confirmed", "resolution_note": "Verified against the bank's own notice."}""", Ct);
        Assert.Equal(HttpStatusCode.NoContent, decided.StatusCode);

        Assert.Equal(
            "confirmed",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT status FROM abuse_reports WHERE id = $1", [theirReport], Ct));

        using HttpResponseMessage unknown = await fixture.Key.PostRawAsync(
            client, "/api/v1/admin/abuse-reports/" + Guid.NewGuid().ToString() + "/decision", """{"status": "rejected", "resolution_note": "x"}""", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [RequiresDockerFact]
    public async Task AReport_HasTheTimeOfItsEnd_OnlyWhileItIsClosed()
    {
        Fixture fixture = await SeedAsync("abuse-closed", asOperator: true);
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "closed", "https://example.com/", cancellationToken: Ct);
        Guid report = await SeedReportAsync(linkId, fixture.TenantId, "spam", "new");
        using HttpClient client = fixture.Host.CreateDirectClient();
        List<string> closed = [];

        // The last decision opens the closed report again.
        foreach (string status in (string[])["triaged", "confirmed", "rejected", "resolved", "triaged"])
        {
            using HttpResponseMessage decided = await fixture.Key.PostRawAsync(
                client, $"/api/v1/admin/abuse-reports/{report}/decision", $$"""{"status": "{{status}}", "resolution_note": "Decided."}""", Ct);
            Assert.Equal(HttpStatusCode.NoContent, decided.StatusCode);

            if (await HasTimeAsync())
            {
                closed.Add(status);
            }
        }

        Assert.Equal(["rejected", "resolved"], closed);

        // 1.0.0-a3 stored a time for each decision.
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE abuse_reports SET resolved_at = now()", cancellationToken: Ct);
        Assert.False(await HasTimeAsync());

        async Task<bool> HasTimeAsync()
        {
            using HttpResponseMessage list = await fixture.Key.GetAsync(client, "/api/v1/abuse-reports", Ct);
            using JsonDocument page = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct));

            return Assert.Single(page.RootElement.GetProperty("items").EnumerateArray()).TryGetProperty("resolved_at", out _);
        }
    }

    [RequiresDockerFact]
    public async Task Triage_IsRefusedToAnOrdinaryTenant()
    {
        Fixture fixture = await SeedAsync("abuse-triage-plain");
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage queue = await fixture.Key.GetAsync(client, "/api/v1/admin/abuse-reports", Ct);
        using HttpResponseMessage quarantine = await fixture.Key.PostRawAsync(client, "/api/v1/admin/links/1/quarantine", """{"reason": "x"}""", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, queue.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, quarantine.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Quarantine_WithdrawsTheLinkAsAVersionedChange_AndReleaseRestoresIt()
    {
        Fixture fixture = await SeedAsync("abuse-quarantine", asOperator: true);
        Guid customer = await TestSeed.TenantAsync(Database, "abuse-quarantine-customer", cancellationToken: Ct);
        Guid customerDomain = await TestSeed.DomainAsync(Database, customer, TestSeed.UniqueHost("abuse-quarantine-customer"), cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, customer, customerDomain, "bad-link", "https://example.com/", cancellationToken: Ct);
        ControlCredentials customerKey = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, customer, "owner", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = string.Create(CultureInfo.InvariantCulture, $"/api/v1/admin/links/{linkId}/quarantine");

        using HttpResponseMessage noReason = await fixture.Key.PostRawAsync(client, path, "{}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        using HttpResponseMessage quarantined = await fixture.Key.PostRawAsync(client, path, """{"reason": "Confirmed phishing (report 42)."}""", Ct);
        Assert.Equal(HttpStatusCode.NoContent, quarantined.StatusCode);

        Assert.NotNull(await Sql.ScalarAsync<DateTime?>(Database.DataSource, "SELECT quarantined_at FROM links WHERE id = $1", [linkId], Ct));
        Assert.Equal(2, await Sql.ScalarAsync<int>(Database.DataSource, "SELECT version FROM links WHERE id = $1", [linkId], Ct));
        Assert.Equal(
            "Quarantined by abuse enforcement.",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT change_note FROM link_versions WHERE link_id = $1 ORDER BY version DESC LIMIT 1",
                [linkId],
                Ct));

        // The owning tenant no longer sees the link through the ordinary list, and the enforcement
        // audit trail names the reason.
        using HttpResponseMessage list = await customerKey.GetAsync(client, "/api/v1/links", Ct);
        using JsonDocument page = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, page.RootElement.GetProperty("items").GetArrayLength());

        using HttpResponseMessage again = await fixture.Key.PostRawAsync(client, path, """{"reason": "still bad"}""", Ct);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(2, await Sql.ScalarAsync<int>(Database.DataSource, "SELECT version FROM links WHERE id = $1", [linkId], Ct));

        using HttpResponseMessage released = await fixture.Key.PostRawAsync(client, path + "/release", """{"reason": "Appeal upheld."}""", Ct);
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        Assert.Null(await Sql.ScalarAsync<DateTime?>(Database.DataSource, "SELECT quarantined_at FROM links WHERE id = $1", [linkId], Ct));
        Assert.Equal(3, await Sql.ScalarAsync<int>(Database.DataSource, "SELECT version FROM links WHERE id = $1", [linkId], Ct));

        using HttpResponseMessage visibleAgain = await customerKey.GetAsync(client, "/api/v1/links", Ct);
        using JsonDocument restored = JsonDocument.Parse(await visibleAgain.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, restored.RootElement.GetProperty("items").GetArrayLength());

        using HttpResponseMessage unknown = await fixture.Key.PostRawAsync(client, "/api/v1/admin/links/999999999999/quarantine", """{"reason": "x"}""", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    /// <summary>
    /// A person can have no identifier, because not each identity provider has a UUID for its users. The decision is still the
    /// one of an operator.
    /// </summary>
    [RequiresDockerFact]
    public async Task TheMetricOfTheQuarantine_SaysWhetherAnOperatorDecided()
    {
        Fixture fixture = await SeedAsync("abuse-counted", asOperator: true);
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "counted", "https://example.com/", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = string.Create(CultureInfo.InvariantCulture, $"/api/v1/admin/links/{linkId}/quarantine");
        List<string> counted = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, meters) =>
        {
            if (instrument.Meter.Name == AbuseMetrics.MeterName && instrument.Name == "kyberware.abuse.quarantines")
            {
                meters.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            counted.Add(string.Join(' ', tags.ToArray().Select(static tag => tag.Value))));
        listener.Start();

        using HttpResponseMessage quarantined = await fixture.Key.PostRawAsync(client, path, """{"reason": "Phishing."}""", Ct);
        using HttpResponseMessage released = await fixture.Key.PostRawAsync(client, path + "/release", """{"reason": "Appeal upheld."}""", Ct);

        await using AsyncServiceScope scope = fixture.Host.Services.CreateAsyncScope();
        LinkQuarantineService quarantine = scope.ServiceProvider.GetRequiredService<LinkQuarantineService>();
        LocatedLink? link = await scope.ServiceProvider.GetRequiredService<AbuseLinkLocator>().FindByIdAsync(linkId, Ct);
        Assert.NotNull(link);
        Assert.True(await quarantine.QuarantineAsync(link, "Phishing.", new RequestActor(KyberwareCaller.UserActor, null), Ct));
        Assert.True(await quarantine.ReleaseAsync(link, "Appeal upheld.", RequestActor.System, Ct));

        Assert.Equal(["quarantine operator", "release operator", "quarantine operator", "release system"], counted);
    }

    [RequiresDockerFact]
    public async Task AQuarantinedLink_CannotBeChangedArchivedOrDeleted_AndTheAnswerSaysWhy()
    {
        Fixture fixture = await SeedAsync("abuse-withdrawn");
        long linkId = await TestSeed.LinkAsync(
            Database,
            fixture.TenantId,
            fixture.DomainId,
            "withdrawn",
            "https://example.com/",
            quarantinedAt: DateTimeOffset.UtcNow,
            cancellationToken: Ct);

        // An open report also stops a deletion. The answer must name the quarantine, which stops everything.
        _ = await SeedReportAsync(linkId, fixture.TenantId, "phishing", "confirmed");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "abuse-withdrawn-other", cancellationToken: Ct);
        ControlCredentials other = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, otherTenant, "owner", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();
        string path = string.Create(CultureInfo.InvariantCulture, $"/api/v1/links/{linkId}");

        // The PATCH is also invalid. The quarantine comes first: a correct request would not help either.
        foreach ((HttpMethod method, string route, string? body) in new (HttpMethod, string, string?)[]
        {
            (HttpMethod.Patch, path, """{"title": "Clean again", "target_url": ""}"""),
            (HttpMethod.Post, path + "/archive", null),
            (HttpMethod.Delete, path, null),
        })
        {
            using HttpResponseMessage refused = await fixture.Key.SendRawAsync(client, method, route, body, null, Ct);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
            Assert.Equal(ProblemCodes.LinkQuarantined, problem.RootElement.GetProperty("type").GetString());
            Assert.Contains("operator", problem.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);

            // Another tenant must not learn that the link exists.
            using HttpResponseMessage foreign = await other.SendRawAsync(client, method, route, body, null, Ct);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        }

        Assert.Equal(1, await Sql.ScalarAsync<int>(Database.DataSource, "SELECT version FROM links WHERE id = $1", [linkId], Ct));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log", cancellationToken: Ct));

        using HttpResponseMessage read = await fixture.Key.GetAsync(client, path, Ct);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    /// <summary>All replicas together permit the configured number, on the management API and on the public form.</summary>
    [RequiresDockerFact]
    public async Task TwoReplicas_PermitTheConfiguredNumberTogether()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "two-replicas", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions>[] hosts = [.. Enumerable.Range(0, 2).Select(_ => StartControl(static settings =>
        {
            settings["Kyberware:RateLimits:ReadPerMinute"] = "10";
            settings["Kyberware:Abuse:ReportsPerHourPerIp"] = "4";
        }))];
        HttpClient[] replicas = [.. hosts.Select(static host => host.CreateDirectClient())];
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(hosts[0], Database, tenantId, KyberwareRoles.Owner, Ct);

        // The test client has no address, so the reports of the other tests are in the same counter.
        await using ConnectionMultiplexer valkey = await ConnectionMultiplexer.ConnectAsync(Infrastructure.ValkeyConnectionString);
        _ = await valkey.GetDatabase().KeyDeleteAsync("kyberware:rl:ctrl:abuse|unknown");
        int reads = 0;
        int reports = 0;

        for (int i = 0; i < 40; i++)
        {
            using HttpResponseMessage read = await key.GetAsync(replicas[i % 2], "/api/v1/tenants/me", Ct);
            reads += read.StatusCode == HttpStatusCode.OK ? 1 : 0;
        }

        for (int i = 0; i < 12; i++)
        {
            using HttpResponseMessage report = await ReportAsync(
                replicas[i % 2], """{"url": "https://example.test/x", "reason": "phishing"}""");
            reports += report.StatusCode == HttpStatusCode.Accepted ? 1 : 0;
        }

        Assert.Equal((10, 4), (reads, reports));
    }

    private static async Task<HttpResponseMessage> ReportAsync(HttpClient client, string json)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/abuse-reports", UriKind.Relative));
        request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        return await client.SendAsync(request, Ct);
    }

    private async Task<Guid> SeedReportAsync(long linkId, Guid tenantId, string reason, string status)
    {
        return await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            """
            INSERT INTO abuse_reports (link_id, tenant_id, reason, status)
            VALUES ($1, $2, $3, $4)
            RETURNING id
            """,
            [linkId, tenantId, reason, status],
            Ct);
    }

    private async Task<Fixture> SeedAsync(string name, bool asOperator = false, TimeProvider? clock = null)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl(settings =>
        {
            // The public form is limited per source address; a test that reports several times
            // from the same loopback address must not trip it.
            settings["Kyberware:Abuse:ReportsPerHourPerIp"] = "1000";

            if (asOperator)
            {
                settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString();
            }
        },
        replaceServices: services => services.AddSingleton(clock ?? TimeProvider.System));
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);
        return new Fixture(controlHost, key, tenantId, domainId, host);
    }

    /// <summary>A clock that never gives the same time again, and on which a short wait ends immediately.</summary>
    private sealed class EagerClock : TimeProvider
    {
        private int _readings;

        internal ConcurrentQueue<TimeSpan> Waits { get; } = new();

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddMilliseconds(5 * Interlocked.Increment(ref _readings));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Enqueue(dueTime);

            return base.CreateTimer(callback, state, dueTime <= SubmitAbuseReport.TimeOfAnAnswer ? TimeSpan.Zero : dueTime, period);
        }
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        Guid DomainId,
        string DomainHost);
}
