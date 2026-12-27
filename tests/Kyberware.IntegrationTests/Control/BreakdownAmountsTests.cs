using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Analytics.Postgres;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.DependencyInjection;

using Parquet.Serialization;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The conversion values of a breakdown on their full way: an SDK sends them with <c>POST /v1/events</c>,
/// <c>POST /v1/resolve</c> attributes the installation to a click, and the report adds them for the group of this click.
/// </summary>
/// <remarks>
/// Only the clicks are written with SQL, because the edge node writes them, and it is not a part of this test. Each event
/// and each attribution is a row that the control plane stored itself: up to <c>1.0.0-a3</c>, this report looked for a click
/// identifier in the events, and no stored event has one.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class BreakdownAmountsTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task Amounts_AreAddedForEachCurrency_AndForTheGroupOfTheClick()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-currency");
        Click ios = await ClickAsync(control, shop, hoursAgo: 3, "iOS");
        Click android = await ClickAsync(control, shop, hoursAgo: 2, "Android");
        _ = await ClickAsync(control, shop, hoursAgo: 1, "Android");
        Assert.True(await ResolveAsync(client, shop, "buyer-1", ios));
        Assert.True(await ResolveAsync(client, shop, "buyer-2", android));

        await SendAsync(
            client,
            shop,
            "buyer-1",
            Conversion(100.5m, "EUR"),
            Conversion(20m, "EUR"),
            Conversion(5m, " usd "),
            Conversion(3m),
            Conversion(1.25m, "euro"),
            Conversion(value: null, "EUR"),
            """{"type": "custom", "name": "wishlist", "value": 1000, "currency": "EUR"}""",
            """{"type": "session", "value": 1000, "currency": "EUR"}""");
        await SendAsync(client, shop, "buyer-2", Conversion(7m, "EUR"), Conversion(-2.0001m, "EUR"), Conversion(0m, "CZK"));

        // Installations without a click: nobody knows the group of what they bought.
        await SendAsync(client, shop, "organic", Conversion(50m, "EUR"));
        await SendAsync(client, shop, "direct-open", $$"""{"type": "link_open", "url": "https://{{shop.Host}}/sale"}""", Conversion(40m, "EUR"));
        Assert.Equal(
            ["direct_open -"],
            await Sql.StringsAsync(
                Database.DataSource, "SELECT match_type || ' ' || coalesce(click_id, '-') FROM attributions WHERE click_id IS NULL", cancellationToken: Ct));

        // This is why the report cannot find a conversion by a click of the event.
        Assert.Equal(
            0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events WHERE click_id IS NOT NULL", cancellationToken: Ct));
        Assert.Equal(
            ["android 2 1 [CZK=0.0000;EUR=4.9999]", "ios 1 1 [EUR=120.5000;USD=5.0000;-=4.2500]"],
            await BreakdownAsync(client, shop, "dimension=platform"));

        // The limit is about the keys. A key keeps all its amounts.
        Assert.Equal(["android 2 1 [CZK=0.0000;EUR=4.9999]"], await BreakdownAsync(client, shop, "dimension=platform&limit=1"));
    }

    [RequiresDockerFact]
    public async Task AnEvent_CountsFromTheInstantOfTheClick_AndNotBefore()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-before");
        Click click = await ClickAsync(control, shop, hoursAgo: 2, "Android");

        // The app can be on the device before the click, and then it has already sent events.
        await SendAsync(client, shop, "buyer", Conversion(1000m, "EUR", click.OccurredAt.AddHours(-1)));
        Assert.True(await ResolveAsync(client, shop, "buyer", click));
        await SendAsync(
            client,
            shop,
            "buyer",
            Conversion(100m, "EUR", click.OccurredAt.AddMilliseconds(-1)),
            Conversion(1m, "EUR", click.OccurredAt),
            Conversion(2m, "EUR", click.OccurredAt.AddHours(1)));

        Assert.Equal(["android 1 1 [EUR=3.0000]"], await BreakdownAsync(client, shop, "dimension=platform"));
    }

    [RequiresDockerFact]
    public async Task AnAmount_BelongsToThePeriodOfItsClick()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-period");
        Click click = await ClickAsync(control, shop, hoursAgo: 5, "Android");
        Assert.True(await ResolveAsync(client, shop, "buyer", click));
        await SendAsync(client, shop, "buyer", Conversion(1m, "EUR", click.OccurredAt.AddHours(1)), Conversion(2m, "EUR", click.OccurredAt.AddHours(4)));

        // The second conversion is newer than the end of the first period. The CLI client adds such periods, so each amount
        // must be in exactly one of them.
        Assert.Equal(
            ["android 1 1 [EUR=3.0000]"],
            await BreakdownAsync(client, shop, "dimension=platform&" + Period(click.OccurredAt.AddHours(-1), click.OccurredAt.AddHours(2))));
        Assert.Empty(await BreakdownAsync(client, shop, "dimension=platform&" + Period(click.OccurredAt.AddHours(2), click.OccurredAt.AddHours(5))));
    }

    [RequiresDockerFact]
    public async Task TheSameInstallationId_InTwoTenantsAndTwoApps_KeepsTheAmountsApart()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop mine = await SeedShopAsync(control, "amounts-mine");
        Shop theirs = await SeedShopAsync(control, "amounts-theirs");
        Shop tablet = mine with { App = await SeedAppAsync(control, mine.TenantId, mine.DomainId, "sk.example.tablet") };
        Shop kiosk = mine with { App = await SeedAppAsync(control, mine.TenantId, mine.DomainId, "sk.example.kiosk") };
        long tabletLink = await TestSeed.LinkAsync(Database, mine.TenantId, mine.DomainId, "tablet", "https://shop.example.test/", cancellationToken: Ct);
        const string Id = "9f2c1b64-0c3f-4a8e-9c2d-8f4c1f0a77b1";

        Assert.True(await ResolveAsync(client, mine, Id, await ClickAsync(control, mine, hoursAgo: 3, "Android")));
        Assert.True(await ResolveAsync(client, tablet, Id, await ClickAsync(control, mine, hoursAgo: 2, "Android", tabletLink)));
        Assert.True(await ResolveAsync(client, theirs, Id, await ClickAsync(control, theirs, hoursAgo: 1, "iOS")));
        await SendAsync(client, mine, Id, Conversion(1m, "EUR"));
        await SendAsync(client, tablet, Id, Conversion(20m, "EUR"));
        await SendAsync(client, theirs, Id, Conversion(300m, "EUR"), Conversion(300m));

        // The same identifier again, in an app of the first tenant that has no attribution.
        await SendAsync(client, kiosk, Id, Conversion(4000m, "EUR"));

        Assert.Equal(
            [$"{mine.LinkId} 1 1 [EUR=1.0000]", $"{tabletLink} 1 1 [EUR=20.0000]"],
            await BreakdownAsync(client, mine, "dimension=link"));
        Assert.Equal([$"{theirs.LinkId} 1 1 [EUR=300.0000;-=300.0000]"], await BreakdownAsync(client, theirs, "dimension=link"));

        // Without a filter by the tenant on each table, a filter by the link of the other tenant would be enough to read it.
        Assert.Empty(await BreakdownAsync(client, mine, "dimension=link&link_id=" + theirs.LinkId.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// One click is worth one installation: the control plane refuses the second one, and a unique index guarantees it. The
    /// last part removes this index. The report must still count each click and each conversion one time, because a join that
    /// multiplies rows gives amounts that look correct.
    /// </summary>
    [RequiresDockerFact]
    public async Task AClickThatTwoInstallationsClaim_GivesEachAmountOneTime()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-two");
        Click click = await ClickAsync(control, shop, hoursAgo: 2, "Android");

        Assert.True(await ResolveAsync(client, shop, "first", click));
        Assert.False(await ResolveAsync(client, shop, "second", click));
        await SendAsync(client, shop, "first", Conversion(1m, "EUR"), Conversion(2m, "EUR"), Conversion(4m, "USD"));
        await SendAsync(client, shop, "second", Conversion(10m, "EUR"), Conversion(20m, "EUR"));

        Assert.Equal(["android 1 1 [EUR=3.0000;USD=4.0000]"], await BreakdownAsync(client, shop, "dimension=platform"));

        int changed = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            DROP INDEX uq_attributions_click;
            UPDATE attributions AS a
            SET click_id = other.click_id, link_id = other.link_id, match_type = other.match_type, confidence = other.confidence
            FROM attributions AS other
            WHERE a.match_type = 'none' AND other.click_id IS NOT NULL;
            """,
            cancellationToken: Ct);

        Assert.Equal(1, changed);
        Assert.Equal(["android 1 2 [EUR=33.0000;USD=4.0000]"], await BreakdownAsync(client, shop, "dimension=platform"));
    }

    [RequiresDockerFact]
    public async Task TheFilters_ReachTheAmounts()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-filters");
        long otherLink = await TestSeed.LinkAsync(Database, shop.TenantId, shop.DomainId, "other", "https://shop.example.test/", cancellationToken: Ct);
        Guid campaign = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Winter') RETURNING id",
            [shop.TenantId],
            Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET campaign_id = $1 WHERE id = $2", [campaign, shop.LinkId], Ct);
        Click ios = await ClickAsync(control, shop, hoursAgo: 3, "iOS");
        Click android = await ClickAsync(control, shop, hoursAgo: 2, "Android", otherLink);
        Assert.True(await ResolveAsync(client, shop, "buyer-1", ios));
        Assert.True(await ResolveAsync(client, shop, "buyer-2", android));
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE click_events SET country = 'SK' WHERE click_id = $1", [ios.Id], Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE click_events SET is_bot = true WHERE click_id = $1", [android.Id], Ct);
        await SendAsync(client, shop, "buyer-1", Conversion(1m, "EUR"));
        await SendAsync(client, shop, "buyer-2", Conversion(20m, "EUR"));

        // The second click is from a crawler, so it counts only when the caller asks for it.
        Assert.Equal(["SK 1 1 [EUR=1.0000]"], await BreakdownAsync(client, shop, "dimension=country"));
        Assert.Equal(
            ["SK 1 1 [EUR=1.0000]", "unknown 1 1 [EUR=20.0000]"],
            await BreakdownAsync(client, shop, "dimension=country&include_bots=true"));

        foreach ((string filter, string row) in new[]
        {
            ("country=SK", $"{campaign} 1 1 [EUR=1.0000]"),
            ("platform=ios", $"{campaign} 1 1 [EUR=1.0000]"),
            ("campaign_id=" + campaign, $"{campaign} 1 1 [EUR=1.0000]"),
            ("platform=android", "unknown 1 1 [EUR=20.0000]"),
            ("link_id=" + otherLink.ToString(CultureInfo.InvariantCulture), "unknown 1 1 [EUR=20.0000]"),
        })
        {
            Assert.Equal([row], await BreakdownAsync(client, shop, "dimension=campaign&include_bots=true&" + filter));
        }
    }

    [RequiresDockerFact]
    public async Task TheAmounts_AreTheSame_WhenTheClicksComeFromTheRollup()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-rollup");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset hour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        string query = "dimension=platform&" + Period(hour.AddHours(-6), hour.AddHours(-1));
        Assert.True(await ResolveAsync(client, shop, "buyer", await ClickAsync(control, shop, hoursAgo: 3, "iOS")));
        await SendAsync(client, shop, "buyer", Conversion(1.5m, "EUR"), Conversion(2m));

        Assert.Equal(["ios 1 1 [EUR=1.5000;-=2.0000]"], await BreakdownAsync(client, shop, query));

        // From here, only the rollup can answer with 11 clicks.
        _ = await control.Services.GetRequiredService<IRollupService>().RunAsync(Ct);
        Assert.Equal(1, await Sql.ExecuteAsync(Database.DataSource, "UPDATE click_rollup_hourly SET clicks = clicks + 10", cancellationToken: Ct));

        Assert.Equal(["ios 11 1 [EUR=1.5000;-=2.0000]"], await BreakdownAsync(client, shop, query));
    }

    [RequiresDockerFact]
    public async Task TheFiles_HaveTheAmountsOfTheReport()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-files");
        Assert.True(await ResolveAsync(client, shop, "buyer", await ClickAsync(control, shop, hoursAgo: 3, "iOS")));
        _ = await ClickAsync(control, shop, hoursAgo: 2, "Android");
        await SendAsync(client, shop, "buyer", Conversion(120.5m, "EUR"), Conversion(3m));

        using HttpResponseMessage csv = await shop.Key.GetAsync(client, "/api/v1/analytics/export?report=breakdown&dimension=platform", Ct);

        Assert.Equal(
            """
            dimension,key,clicks,installs,values
            platform,android,1,0,
            platform,ios,1,1,EUR=120.5000;unknown=3.0000

            """,
            await csv.Content.ReadAsStringAsync(Ct),
            ignoreLineEndingDifferences: true);

        using HttpResponseMessage parquet =
            await shop.Key.GetAsync(client, "/api/v1/analytics/export?report=breakdown&dimension=platform&format=parquet", Ct);
        using MemoryStream file = new(await parquet.Content.ReadAsByteArrayAsync(Ct));
        DeserializationResult<Dictionary<string, object>> read = await ParquetSerializer.DeserializeUntypedAsync(file, cancellationToken: Ct);

        Assert.Equal(["android", "ios EUR=120.5 -=3"], read.Data.Select(Describe));

        static string Describe(Dictionary<string, object> row)
        {
            IEnumerable<string> amounts =
                from amount in ((IEnumerable<object>)row["values"]).Cast<Dictionary<string, object>>()
                select string.Create(CultureInfo.InvariantCulture, $"{amount.GetValueOrDefault("currency", "-")}={(decimal)amount["value"]:0.####}");

            return string.Join(' ', amounts.Prepend((string)row["key"]));
        }
    }

    /// <summary>One conversion in the body of <c>POST /v1/events</c>. Without a time, it happens now.</summary>
    private static string Conversion(decimal? value, string? currency = null, DateTimeOffset? at = null) =>
        JsonSerializer.Serialize(new { Type = "conversion", Name = "purchase", Value = value, Currency = currency, Ts = at }, WireJson.Options);

    private static string Period(DateTimeOffset from, DateTimeOffset to) =>
        string.Create(CultureInfo.InvariantCulture, $"from={from.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}&to={to.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}");

    /// <summary>The rows of a breakdown as texts, for example <c>ios 1 1 [EUR=120.5000;-=3.0000]</c>, the amounts as they are in the answer.</summary>
    private static async Task<string[]> BreakdownAsync(HttpClient client, Shop shop, string query)
    {
        using HttpResponseMessage response = await shop.Key.GetAsync(client, "/api/v1/analytics/breakdown?" + query, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using JsonDocument document = JsonDocument.Parse(body);

        return
        [
            .. from row in document.RootElement.GetProperty("rows").EnumerateArray()
               let amounts = from amount in row.GetProperty("values").EnumerateArray()
                             let currency = amount.TryGetProperty("currency", out JsonElement code) ? code.GetString() : "-"
                             select currency + "=" + amount.GetProperty("value").GetRawText()
               select $"{row.GetProperty("key").GetString()} {row.GetProperty("clicks")} {row.GetProperty("installs")} [{string.Join(';', amounts)}]",
        ];
    }

    /// <summary>Sends events as an SDK does, and expects that the control plane stores each of them.</summary>
    private static async Task SendAsync(HttpClient client, Shop shop, string installId, params string[] events)
    {
        using HttpResponseMessage response = await shop.App.PostRawAsync(
            client, "/v1/events", $$"""{"install_id": "{{installId}}", "platform": "android", "events": [{{string.Join(',', events)}}]}""", Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(
            (events.Length, 0),
            (document.RootElement.GetProperty("accepted").GetInt32(), document.RootElement.GetProperty("rejected").GetInt32()));
    }

    /// <summary>Lets an installation claim a click with the install referrer, and says whether it got it.</summary>
    private static async Task<bool> ResolveAsync(HttpClient client, Shop shop, string installId, Click click)
    {
        using HttpResponseMessage response = await shop.App.PostRawAsync(
            client,
            "/v1/resolve",
            $$"""
              {"consent": {"analytics": true, "attribution": true, "ts": "2026-09-01T10:00:00Z"},
               "install_id": "{{installId}}", "platform": "android", "referrer": "dl_cid={{click.Id}}"}
              """,
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        return document.RootElement.GetProperty("matched").GetBoolean();
    }

    /// <summary>Writes a click with an identifier of the host, at exactly the instant that the identifier holds.</summary>
    private async Task<Click> ClickAsync(
        KyberwareTestHost<KyberwareControlOptions> control, Shop shop, double hoursAgo, string osFamily, long? linkId = null)
    {
        IClickIdCodec codec = control.Services.GetRequiredService<IClickIdCodec>();
        string clickId = codec.New(DateTimeOffset.UtcNow.AddHours(-hoursAgo));
        Assert.True(codec.TryDecode(clickId, out DateTimeOffset occurredAt, out _));
        await TestSeed.ClickEventAsync(
            Database, shop.TenantId, linkId ?? shop.LinkId, clickId, occurredAt, osFamily: osFamily, cancellationToken: Ct);

        return new Click(clickId, occurredAt);
    }

    /// <summary>Seeds a tenant in the consent mode <c>full</c> with a short link, an app with its SDK key, and a key for the reports.</summary>
    private async Task<Shop> SeedShopAsync(KyberwareTestHost<KyberwareControlOptions> control, string name)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "sale", "https://shop.example.test/sale", cancellationToken: Ct);

        return new Shop(
            tenantId,
            domainId,
            host,
            linkId,
            await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "viewer", Ct),
            await SeedAppAsync(control, tenantId, domainId, "sk.example.shop"));
    }

    private async Task<ControlCredentials> SeedAppAsync(
        KyberwareTestHost<KyberwareControlOptions> control, Guid tenantId, Guid domainId, string bundleId)
    {
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "android", bundleId, cancellationToken: Ct);

        return await ControlCredentials.IssueSdkKeyAsync(control, Database, tenantId, appId, Ct);
    }

    private sealed record Click(string Id, DateTimeOffset OccurredAt);

    private sealed record Shop(Guid TenantId, Guid DomainId, string Host, long LinkId, ControlCredentials Key, ControlCredentials App);
}
