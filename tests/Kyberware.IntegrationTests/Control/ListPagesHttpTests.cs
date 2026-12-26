using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The pages of all thirteen lists of the management API, against a real PostgreSQL: a client that follows
/// <c>next_cursor</c> gets each row one time and in the documented order, also when rows come and go in the meantime.
/// </summary>
/// <remarks>
/// The expected order is a SQL statement of this test and not the code of the product. In each list by time, three rows
/// have an equal time, because all deliveries of one event have the same one.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class ListPagesHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string NewestFirst = "created_at DESC, id DESC";
    private const string OldestFirst = "created_at, id";

    /// <summary>The time of row <c>$2</c>. Rows 2, 3 and 4 have the same one.</summary>
    private const string TimeOfTheRow =
        "'2026-03-01T10:00:00Z'::timestamptz + make_interval(secs => CASE WHEN $2 BETWEEN 2 AND 4 THEN 2 ELSE $2 END)";

    private const string AbuseReport =
        $"""
         INSERT INTO abuse_reports (link_id, tenant_id, reason, created_at)
         SELECT id, tenant_id, 'spam', {TimeOfTheRow} FROM links WHERE id = 6000 AND tenant_id = $1
         """;

    /// <summary>
    /// The lists. <c>Insert</c> writes row <c>$2</c> below the parent <c>$1</c>. <c>Member</c> identifies an item of the
    /// answer, and <c>Column</c> has the same value in the table.
    /// </summary>
    private static readonly Dictionary<string, PagedList> Lists = new(StringComparer.Ordinal)
    {
        ["short links"] = new(
            "/api/v1/links", "id", "links", "id", NewestFirst, Parent.Domain,
            $"""
             INSERT INTO links (id, tenant_id, domain_id, slug, target_url, created_at)
             SELECT 7000 + $2, tenant_id, id, 'page-' || $2, 'https://example.com/', {TimeOfTheRow} FROM domains WHERE id = $1
             """),
        ["versions of a short link"] = new(
            "/api/v1/links/6000/versions", "version", "link_versions", "version", "version DESC", Parent.Tenant,
            "INSERT INTO link_versions (link_id, version) SELECT id, $2 FROM links WHERE id = 6000 AND tenant_id = $1"),
        ["templates"] = new(
            "/api/v1/links/templates", "id", "campaigns", "id", NewestFirst, Parent.Tenant,
            $"INSERT INTO campaigns (tenant_id, name, created_at) VALUES ($1, 'page-' || $2, {TimeOfTheRow})"),
        ["domains"] = new(
            "/api/v1/domains", "host", "domains", "host", "host", Parent.Tenant,
            "INSERT INTO domains (tenant_id, host) VALUES ($1, 'page-' || $2 || '.kyberware.test')"),
        ["verifications of a domain"] = new(
            "/api/v1/domains/{0}/verifications", "http_status", "domain_verifications", "http_status",
            "checked_at DESC, id DESC", Parent.Domain,
            $"""
             INSERT INTO domain_verifications (domain_id, kind, status, http_status, checked_at)
             VALUES ($1, 'aasa', 'ok', 200 + $2, {TimeOfTheRow})
             """),
        ["applications"] = new(
            "/api/v1/apps", "bundle_id", "apps", "bundle_id", "platform, bundle_id", Parent.Tenant,
            """
            INSERT INTO apps (tenant_id, platform, bundle_id)
            VALUES ($1, CASE WHEN $2 % 2 = 0 THEN 'android' ELSE 'ios' END, 'test.page' || $2)
            """),
        ["SDK keys of an application"] = new(
            "/api/v1/apps/{0}/sdk-keys", "prefix", "sdk_keys", "key_prefix", NewestFirst, Parent.App,
            $"""
             INSERT INTO sdk_keys (tenant_id, app_id, key_prefix, hash, created_at)
             SELECT tenant_id, id, 'page-' || $2, '\x00'::bytea, {TimeOfTheRow} FROM apps WHERE id = $1
             """),
        ["API keys"] = new(
            "/api/v1/api-keys", "prefix", "api_keys", "prefix", NewestFirst, Parent.Tenant,
            $"""
             INSERT INTO api_keys (tenant_id, name, prefix, hash, role, created_at)
             VALUES ($1, 'page', 'page-' || $2, '\x00', 'viewer', {TimeOfTheRow})
             """),
        ["tenants"] = new(
            "/api/v1/tenants", "slug", "tenants", "slug", "id", Parent.Tenant,
            """
            INSERT INTO tenants (slug, name, status, consent_mode)
            SELECT 'page-' || $2, name, status, consent_mode FROM tenants WHERE id = $1
            """),
        ["webhooks"] = new(
            "/api/v1/webhooks", "id", "webhook_subscriptions", "id", NewestFirst, Parent.Tenant,
            $"""
             INSERT INTO webhook_subscriptions (tenant_id, url, secret_encrypted, event_types, created_at)
             VALUES ($1, 'https://example.com/' || $2, '\x00', ARRAY['link.created'], {TimeOfTheRow})
             """),
        ["webhook deliveries"] = new(
            "/api/v1/webhooks/deliveries", "id", "webhook_deliveries", "id", NewestFirst, Parent.Webhook,
            $"""
             INSERT INTO webhook_deliveries (tenant_id, subscription_id, event_type, created_at)
             SELECT tenant_id, id, 'link.created', {TimeOfTheRow} FROM webhook_subscriptions WHERE id = $1
             """),
        ["abuse reports of a tenant"] = new(
            "/api/v1/abuse-reports", "id", "abuse_reports", "id", OldestFirst, Parent.Tenant, AbuseReport),
        ["abuse reports of all tenants"] = new(
            "/api/v1/admin/abuse-reports", "id", "abuse_reports", "id", OldestFirst, Parent.Tenant, AbuseReport),
    };

    /// <summary>What the rows of a list belong to.</summary>
    private enum Parent
    {
        Tenant,
        Domain,
        App,
        Webhook,
    }

    /// <summary>The names of the lists.</summary>
    public static TheoryData<string> Names => [.. Lists.Keys];

    [RequiresDockerTheory]
    [MemberData(nameof(Names))]
    public async Task EachRow_IsOnOnePage_InTheOrderOfTheList(string name)
    {
        PagedList list = Lists[name];
        Fixture fixture = await SeedAsync();
        await InsertAsync(fixture, list, 1, 5);
        IReadOnlyList<string> expected = await OrderAsync(list);

        foreach (int limit in (int[])[1, 2, expected.Count - 1, expected.Count, expected.Count + 1])
        {
            List<Page> pages = await PagesAsync(fixture, list, Limit(limit));

            // Also a last page that is full has no cursor, so there is never an empty page.
            Assert.Equal(expected, pages.SelectMany(page => page.Items));
            Assert.Equal((expected.Count + limit - 1) / limit, pages.Count);
            Assert.All(pages.SkipLast(1), page => Assert.Equal(limit, page.Items.Count));
        }
    }

    [RequiresDockerTheory]
    [MemberData(nameof(Names))]
    public async Task ARowThatComesOrGoesBetweenTwoPages_DoesNotHideAnother(string name)
    {
        PagedList list = Lists[name];
        Fixture fixture = await SeedAsync();
        await InsertAsync(fixture, list, 1, 5);
        IReadOnlyList<string> before = await OrderAsync(list);
        Page first = await PageAsync(fixture, list, Limit(2));
        Assert.Equal(before.Take(2), first.Items);

        // A new row comes, the row of the cursor goes, and a row that is not read yet goes.
        await InsertAsync(fixture, list, 6, 6);
        IReadOnlyList<string> withTheNewRow = await OrderAsync(list);
        await DeleteAsync(list, before[1]);
        await DeleteAsync(list, before[3]);

        List<Page> rest = await PagesAsync(fixture, list, Limit(2), first.NextCursor);

        Assert.Equal(
            withTheNewRow.SkipWhile(row => row != before[1]).Skip(1).Where(row => row != before[3]),
            rest.SelectMany(page => page.Items));
    }

    [RequiresDockerFact]
    public async Task AReportThatIsDecidedBetweenTwoPages_DoesNotHideAnother()
    {
        // If the position were a number of rows, each decision would move the next report to the page that is already read.
        const string onlyNew = "status=new&limit=2";
        PagedList list = Lists["abuse reports of all tenants"];
        Fixture fixture = await SeedAsync();
        await InsertAsync(fixture, list, 1, 5);
        IReadOnlyList<string> reports = await OrderAsync(list);
        Page first = await PageAsync(fixture, list, onlyNew);

        foreach (string report in first.Items)
        {
            using HttpResponseMessage decided = await fixture.Key.PostRawAsync(
                fixture.Client,
                list.Path + "/" + report + "/decision",
                """{"status": "rejected", "resolution_note": "Not spam."}""",
                Ct);
            Assert.Equal(HttpStatusCode.NoContent, decided.StatusCode);
        }

        List<Page> rest = await PagesAsync(fixture, list, onlyNew, first.NextCursor);

        Assert.Equal(reports.Skip(2), rest.SelectMany(page => page.Items));
    }

    [RequiresDockerFact]
    public async Task WithoutALimit_APageHas50Items()
    {
        PagedList list = Lists["templates"];
        Fixture fixture = await SeedAsync();
        await InsertAsync(fixture, list, 1, 51);

        Assert.Equal([50, 1], (await PagesAsync(fixture, list, filters: null)).Select(page => page.Items.Count));
        Assert.Equal([51], (await PagesAsync(fixture, list, Limit(200))).Select(page => page.Items.Count));
    }

    [RequiresDockerFact]
    public async Task NoList_AcceptsAWrongLimit_OrTheCursorOfAnotherList()
    {
        Fixture fixture = await SeedAsync();
        Dictionary<string, string> cursors = new(StringComparer.Ordinal);

        foreach ((string name, PagedList list) in Lists)
        {
            await InsertAsync(fixture, list, 1, 2);
            cursors[name] = Assert.IsType<string>((await PageAsync(fixture, list, Limit(1))).NextCursor);
        }

        foreach ((string name, PagedList list) in Lists)
        {
            await AssertRefusedAsync(fixture, list, Limit(0), "limit", "The value must be from 1 to 200.");
            await AssertRefusedAsync(fixture, list, Limit(201), "limit", "The value must be from 1 to 200.");
            await AssertNoCursorAsync(fixture, list, string.Empty);

            foreach (string other in cursors.Where(cursor => cursor.Key != name).Select(cursor => cursor.Value))
            {
                await AssertNoCursorAsync(fixture, list, other);
            }

            // PostgreSQL takes neither a text with the character U+0000 nor a time that is not in UTC.
            string[] parts = JsonSerializer.Deserialize<string[]>(Base64Url.DecodeFromChars(cursors[name])) ?? [];
            await AssertNoCursorAsync(fixture, list, CursorOf([.. parts.SkipLast(1), parts[^1] + "\0"]));

            if (parts[1].EndsWith("+00:00", StringComparison.Ordinal))
            {
                parts[1] = parts[1].Replace("+00:00", "+01:00", StringComparison.Ordinal);
                await AssertNoCursorAsync(fixture, list, CursorOf(parts));
            }
        }
    }

    [RequiresDockerFact]
    public async Task ACursorOfAnotherTenant_GivesOnlyTheRowsOfTheCaller()
    {
        PagedList list = Lists["short links"];
        Fixture fixture = await SeedAsync();
        await InsertAsync(fixture, list, 1, 5);
        Guid otherTenant = await TestSeed.TenantAsync(Database, "pages-other", cancellationToken: Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("pages-other"), cancellationToken: Ct);
        ControlCredentials other = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, otherTenant, "owner", Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO links (id, tenant_id, domain_id, slug, target_url, created_at)
            VALUES (8001, $1, $2, 'theirs-old', 'https://example.com/', '2026-02-01T10:00:00Z'),
                   (8002, $1, $2, 'theirs-new', 'https://example.com/', '2026-04-01T10:00:00Z')
            """,
            [otherTenant, otherDomain],
            Ct);

        Page mine = await PageAsync(fixture, list, Limit(2));
        Page theirs = await PageAsync(fixture with { Key = other }, list, filters: null, mine.NextCursor);

        // The cursor is only a position. The rows come from the tenant of the key.
        Assert.Equal(["8001"], theirs.Items);
    }

    private static string Limit(int limit) => "limit=" + limit.ToString(CultureInfo.InvariantCulture);

    private static string CursorOf(params string[] parts) =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(parts));

    private static Task AssertNoCursorAsync(Fixture fixture, PagedList list, string cursor) =>
        AssertRefusedAsync(
            fixture,
            list,
            "cursor=" + cursor,
            "cursor",
            "The value is not a cursor of this list. Without this parameter, the list starts with the first page.");

    private static async Task AssertRefusedAsync(Fixture fixture, PagedList list, string query, string parameter, string sentence)
    {
        string path = fixture.PathOf(list) + "?" + query;
        using HttpResponseMessage response = await fixture.Key.GetAsync(fixture.Client, path, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, path + ": " + body);
        using JsonDocument document = JsonDocument.Parse(body);
        Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());
        JsonProperty error = Assert.Single(document.RootElement.GetProperty("errors").EnumerateObject());
        Assert.Equal(parameter, error.Name);
        Assert.Equal(sentence, error.Value[0].GetString());
    }

    /// <summary>All pages from a cursor to the end of the list.</summary>
    private static async Task<List<Page>> PagesAsync(Fixture fixture, PagedList list, string? filters, string? cursor = null)
    {
        List<Page> pages = [];

        do
        {
            Assert.InRange(pages.Count, 0, 20);
            pages.Add(await PageAsync(fixture, list, filters, cursor));
            cursor = pages[^1].NextCursor;
        }
        while (cursor is not null);

        return pages;
    }

    private static async Task<Page> PageAsync(Fixture fixture, PagedList list, string? filters, string? cursor = null)
    {
        string path = fixture.PathOf(list) + "?" + string.Join('&', new[] { filters, cursor is null ? null : "cursor=" + cursor }.OfType<string>());
        using HttpResponseMessage response = await fixture.Key.GetAsync(fixture.Client, path, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, path + ": " + body);
        using JsonDocument document = JsonDocument.Parse(body);
        bool hasMore = document.RootElement.TryGetProperty("next_cursor", out JsonElement next);

        // There is nothing else, above all no "total": it was the number of items on the page.
        Assert.Equal(hasMore ? 2 : 1, document.RootElement.EnumerateObject().Count());

        return new Page(
            [.. document.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty(list.Member).ToString())],
            hasMore ? next.GetString() : null);
    }

    /// <summary>The rows of a list in the order that this test expects.</summary>
    private Task<IReadOnlyList<string>> OrderAsync(PagedList list) =>
        Sql.StringsAsync(
            Database.DataSource,
            $"SELECT {list.Column}::text AS item FROM {list.Table} ORDER BY {list.Order}",
            cancellationToken: Ct);

    private async Task DeleteAsync(PagedList list, string row) =>
        Assert.Equal(1, await Sql.ExecuteAsync(Database.DataSource, $"DELETE FROM {list.Table} WHERE {list.Column}::text = $1", [row], Ct));

    private async Task InsertAsync(Fixture fixture, PagedList list, int first, int last)
    {
        for (int row = first; row <= last; row++)
        {
            Assert.Equal(1, await Sql.ExecuteAsync(Database.DataSource, list.Insert, [fixture.Parents[list.Parent], row], Ct));
        }
    }

    /// <summary>One tenant, which is the operator of the instance, with one row of each kind that a list can belong to.</summary>
    private async Task<Fixture> SeedAsync()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "pages", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("pages"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "parent", "https://example.com/", linkId: 6000, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "android", "test.parent", cancellationToken: Ct);
        Guid webhookId = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            """
            INSERT INTO webhook_subscriptions (tenant_id, url, secret_encrypted, event_types)
            VALUES ($1, 'https://example.com/parent', '\x00', ARRAY['link.created'])
            RETURNING id
            """,
            [tenantId],
            Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            settings => settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString());
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);

        return new Fixture(host, host.CreateDirectClient(), key, new Dictionary<Parent, Guid>
        {
            [Parent.Tenant] = tenantId,
            [Parent.Domain] = domainId,
            [Parent.App] = appId,
            [Parent.Webhook] = webhookId,
        });
    }

    private sealed record PagedList(
        string Path,
        string Member,
        string Table,
        string Column,
        string Order,
        Parent Parent,
        string Insert);

    private sealed record Page(IReadOnlyList<string> Items, string? NextCursor);

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        HttpClient Client,
        ControlCredentials Key,
        IReadOnlyDictionary<Parent, Guid> Parents)
    {
        /// <summary>The path of a list, with the identifier of what its rows belong to.</summary>
        public string PathOf(PagedList list) => string.Format(CultureInfo.InvariantCulture, list.Path, Parents[list.Parent]);
    }
}
