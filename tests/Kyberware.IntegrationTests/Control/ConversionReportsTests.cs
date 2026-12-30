using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Analytics.Postgres;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Ports;

using Microsoft.Extensions.DependencyInjection;

using Parquet.Serialization;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The conversions in the reports on their full way: an SDK sends them with <c>POST /v1/events</c>, <c>POST /v1/resolve</c>
/// attributes the installation to a click, a breakdown adds the values for the group of this click, and the time series and
/// the funnel count the conversions for its short link.
/// </summary>
/// <remarks>
/// Only the clicks are written with SQL, because the edge node writes them, and it is not a part of this test. Each event
/// and each attribution is a row that the control plane stored itself: up to <c>1.0.0-a3</c>, the reports looked for a click
/// identifier or a short link in the events, and no stored conversion has one.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class ConversionReportsTests(KyberwareInfrastructureFixture infrastructure)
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

        // This limit is about the keys, and not about their amounts.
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
    public async Task TheSeriesAndTheFunnel_CountTheConversionsOfALink_AsABreakdownDoes()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "conversions-link");
        Shop theirs = await SeedShopAsync(control, "conversions-theirs");
        Shop iosApp = shop with { App = await SeedAppAsync(control, shop.TenantId, shop.DomainId, "sk.example.ios"), Platform = "ios" };
        long otherLink = await TestSeed.LinkAsync(Database, shop.TenantId, shop.DomainId, "other", "https://shop.example.test/", cancellationToken: Ct);
        Guid winter = await CampaignAsync(shop, "Winter");
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET campaign_id = $1 WHERE id = $2", [winter, shop.LinkId], Ct);
        Click click = await ClickAsync(control, shop, hoursAgo: 5, "Android");
        Click iosClick = await ClickAsync(control, shop, hoursAgo: 5, "iOS");
        Assert.True(await ResolveAsync(client, shop, "buyer-1", click));
        Assert.True(await ResolveAsync(client, iosApp, "buyer-2", iosClick));
        Assert.True(await ResolveAsync(client, shop, "buyer-3", await ClickAsync(control, shop, hoursAgo: 4, "Android", otherLink)));
        Assert.True(await ResolveAsync(client, theirs, "buyer-1", await ClickAsync(control, theirs, hoursAgo: 4, "Android")));

        // The first event is older than the click, and the last one is no conversion.
        await SendAsync(
            client,
            shop,
            "buyer-1",
            Conversion(1000m, "EUR", click.OccurredAt.AddMilliseconds(-1)),
            Conversion(1m, "EUR", click.OccurredAt),
            Conversion(2m, "EUR", click.OccurredAt.AddHours(2)),
            Conversion(value: null),
            """{"type": "custom", "name": "wishlist", "value": 1000}""");
        await SendAsync(client, iosApp, "buyer-2", Conversion(4m, "EUR"));
        await SendAsync(client, shop, "buyer-3", Conversion(20m, "EUR"));
        await SendAsync(client, shop, "organic", Conversion(300m, "EUR"));
        await SendAsync(client, theirs, "buyer-1", Conversion(5000m, "EUR"));

        // A direct open has no click. Its conversions count from the time of its attribution.
        string directOpen = $$"""{"type": "link_open", "url": "https://{{shop.Host}}/other"}""";
        await SendAsync(client, shop, "direct", Conversion(6000m, "EUR", DateTimeOffset.UtcNow.AddHours(-1)));
        await SendAsync(client, shop, "direct", directOpen);
        await SendAsync(client, shop, "direct", Conversion(7m, "EUR"));

        string link = "link_id=" + shop.LinkId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal([$"{shop.LinkId} 2 2 [EUR=7.0000]"], await BreakdownAsync(client, shop, "dimension=link&" + link));

        foreach ((string filter, string numbers) in new[]
        {
            (string.Empty, "clicks 3, installs 5, conversions 9"),
            (link, "clicks 2, installs 2, conversions 4"),
            ("campaign_id=" + winter, "clicks 2, installs 2, conversions 4"),
            (link + "&campaign_id=" + winter, "clicks 2, installs 2, conversions 4"),
            ("link_id=" + otherLink.ToString(CultureInfo.InvariantCulture), "clicks 1, installs 2, conversions 2"),
            ("link_id=" + theirs.LinkId.ToString(CultureInfo.InvariantCulture), "clicks 0, installs 0, conversions 0"),
            ("platform=ios", "clicks 1, installs 1, conversions 1"),
            (link + "&platform=android", "clicks 1, installs 1, conversions 3"),
        })
        {
            Assert.Equal(filter + ": " + numbers, filter + ": " + await NumbersAsync(client, shop, filter));
        }
    }

    /// <summary>
    /// An SDK gives each event the time of the device, waits some seconds, and sends the events together. While the device is offline, it
    /// keeps them. So the control plane gets a direct open later than the conversion that came after it.
    /// </summary>
    [RequiresDockerFact]
    public async Task AConversionAfterADirectOpen_Counts_AlsoWhenOneRequestHasBoth()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "conversions-batch");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await SendAsync(
            client, shop, "batched", Conversion(100m, "EUR", now.AddSeconds(-6)), Open(now.AddSeconds(-5)), Conversion(1m, "EUR", now.AddSeconds(-3)));
        await SendAsync(
            client,
            shop,
            "offline",
            Open(now.AddHours(-1)),
            Conversion(2m, "EUR", now.AddMinutes(-50)),
            Conversion(3m, "EUR", now.AddMinutes(-10)));

        // Here, the app asked for a deferred match before the open arrived. The open replaces the answer that there is none.
        Assert.False(await ResolveAsync(client, shop, "asked", new Click("unknown", now)));
        Assert.Equal(
            1L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM attributions WHERE match_type = 'none'", cancellationToken: Ct));
        await SendAsync(client, shop, "asked", Open(now.AddSeconds(-5)), Conversion(4m, "EUR", now.AddSeconds(-4)));

        // Without a time, an event happens when it arrives.
        await SendAsync(client, shop, "timeless", $$"""{"type": "link_open", "url": "https://{{shop.Host}}/sale"}""", Conversion(5m, "EUR"));

        Assert.Equal(
            "clicks 0, installs 4, conversions 5",
            await NumbersAsync(client, shop, "link_id=" + shop.LinkId.ToString(CultureInfo.InvariantCulture)));

        string Open(DateTimeOffset at) =>
            JsonSerializer.Serialize(new { Type = "link_open", Url = $"https://{shop.Host}/sale", Ts = at }, WireJson.Options);
    }

    [RequiresDockerFact]
    public async Task TheConversionsOfALink_AreTheSame_WhenTheClicksComeFromTheRollup()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "conversions-rollup");
        Yesterday day = await SellYesterdayAsync(control, client, shop);
        string link = "link_id=" + shop.LinkId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal("clicks 1, installs 1, conversions 2", await NumbersAsync(client, shop, day.Period));
        Assert.Equal("clicks 1, installs 1, conversions 2", await NumbersAsync(client, shop, day.Period + "&" + link));

        await RunRollupAndMarkItAsync(control);

        // Only the rollup has 11 clicks and 102 conversions. It does not know the link of a conversion, so with a filter the
        // conversions come from the events.
        Assert.Equal("clicks 11, installs 1, conversions 102", await NumbersAsync(client, shop, day.Period));
        Assert.Equal("clicks 11, installs 1, conversions 102", await NumbersAsync(client, shop, day.Period + "&platform=android"));
        Assert.Equal("clicks 11, installs 1, conversions 2", await NumbersAsync(client, shop, day.Period + "&" + link));
        Assert.Equal("clicks 11, installs 1, conversions 2", await NumbersAsync(client, shop, day.Period + "&platform=android&" + link));
        Assert.Equal("clicks 0, installs 0, conversions 0", await NumbersAsync(client, shop, day.Period + "&platform=ios&" + link));
    }

    /// <summary>
    /// A rollup keeps the campaign that the link had when it ran, and it repeats only the last hours. An installation and its
    /// conversions have the campaign that the link has now, so a report must take the present one for the clicks too.
    /// </summary>
    [RequiresDockerFact]
    public async Task ACampaign_HasTheLinksThatItHasNow_AlsoWhenTheClicksComeFromTheRollup()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "conversions-campaign");
        ControlCredentials editor = await ControlCredentials.IssueApiKeyAsync(control, Database, shop.TenantId, "editor", Ct);
        Guid winter = await CampaignAsync(shop, "Winter");
        Guid spring = await CampaignAsync(shop, "Spring");
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET campaign_id = $1 WHERE id = $2", [winter, shop.LinkId], Ct);
        Yesterday day = await SellYesterdayAsync(control, client, shop);
        await RunRollupAndMarkItAsync(control);
        Assert.Equal(
            [$"{winter}"],
            await Sql.StringsAsync(Database.DataSource, "SELECT campaign_id::text FROM click_rollup_hourly", cancellationToken: Ct));

        foreach ((string campaign, string body) in new[]
        {
            (winter.ToString(), "{}"),
            (spring.ToString(), $$"""{"campaign_id": "{{spring}}"}"""),
            ("unknown", """{"campaign_id": null}"""),
        })
        {
            using HttpResponseMessage changed = await editor.PatchRawAsync(
                client, "/api/v1/links/" + shop.LinkId.ToString(CultureInfo.InvariantCulture), body, Ct);
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

            // The first period has full hours, so the clicks come from the rollup. The second one has not.
            Assert.Equal(
                [$"{campaign} 11 1 [EUR=3.0000]"], await BreakdownAsync(client, shop, "dimension=campaign&" + day.Period));
            Assert.Equal(
                [$"{campaign} 1 1 [EUR=3.0000]"], await BreakdownAsync(client, shop, "dimension=campaign&" + day.PeriodInMinutes));

            foreach (Guid filter in new[] { winter, spring })
            {
                bool isNow = campaign == filter.ToString();
                string query = "&campaign_id=" + filter;
                Assert.Equal(
                    isNow ? [$"{shop.LinkId} 11 1 [EUR=3.0000]"] : [],
                    await BreakdownAsync(client, shop, "dimension=link&" + day.Period + query));
                Assert.Equal(
                    isNow ? "clicks 11, installs 1, conversions 2" : "clicks 0, installs 0, conversions 0",
                    await NumbersAsync(client, shop, day.Period + query));
                Assert.Equal(
                    isNow ? "clicks 1, installs 1, conversions 2" : "clicks 0, installs 0, conversions 0",
                    await NumbersAsync(client, shop, day.PeriodInMinutes + query));
            }
        }
    }

    /// <summary>
    /// The rows of the hours keep the campaign that the link had. When it gets another one during the day, one link has two
    /// campaigns on this day, and the row of the day must still have all its clicks.
    /// </summary>
    [RequiresDockerFact]
    public async Task ADay_CountsAllClicksOfALink_AlsoWhenItsCampaignChangedDuringTheDay()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        Shop shop = await SeedShopAsync(control, "campaigns-of-a-day");
        DateTimeOffset yesterday = new(DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(-1), TimeSpan.Zero);

        foreach (int hour in new[] { 6, 12 })
        {
            _ = await ClickAsync(control, shop, (DateTimeOffset.UtcNow - yesterday.AddHours(hour)).TotalHours, "Android");
        }

        IRollupService rollups = control.Services.GetRequiredService<IRollupService>();
        _ = await rollups.RunAsync(Ct);
        Assert.Equal(
            1,
            await Sql.ExecuteAsync(
                Database.DataSource,
                "UPDATE click_rollup_hourly SET campaign_id = $1 WHERE bucket <= $2",
                [await CampaignAsync(shop, "Winter"), yesterday.AddHours(6).UtcDateTime],
                Ct));

        // The next pass computes the same day again.
        _ = await rollups.RunAsync(Ct);

        Assert.Equal(["2"], await Sql.StringsAsync(Database.DataSource, "SELECT clicks::text FROM click_rollup_daily", cancellationToken: Ct));
    }

    /// <summary>A person can sign in or open a link long after the first start of the app. The pass before counted no short link.</summary>
    [RequiresDockerFact]
    public async Task AnInstallation_CountsOnce_AlsoWhenItsMatchComesAfterAPass()
    {
        DateTimeOffset day = new(DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(-2), TimeSpan.Zero);
        MovableClock clock = new(day.AddHours(22));
        KyberwareTestHost<KyberwareControlOptions> control =
            StartControl(replaceServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "installs-late-match");
        IRollupService rollups = control.Services.GetRequiredService<IRollupService>();
        Assert.False(await ResolveAsync(client, shop, "late", new Click("unknown", clock.Now)));

        clock.Now = day.AddDays(1).AddMinutes(15);
        _ = await rollups.RunAsync(Ct);
        await SendAsync(client, shop, "late", $$"""{"type": "link_open", "url": "https://{{shop.Host}}/sale"}""");
        clock.Now = day.AddDays(1).AddMinutes(20);
        _ = await rollups.RunAsync(Ct);

        Assert.Equal("clicks 0, installs 1, conversions 0", await NumbersAsync(client, shop, Period(day, day.AddDays(1))));
        Assert.Equal(
            ["direct_open 1"],
            await Sql.StringsAsync(Database.DataSource, "SELECT match_type || ' ' || matches FROM attribution_quality_daily", cancellationToken: Ct));
    }

    /// <summary>A conversion has the platform of its installation, and a later request can be the first one that names it.</summary>
    [RequiresDockerFact]
    public async Task AConversion_CountsOnce_AlsoWhenItsPlatformIsKnownOnlyAfterAPass()
    {
        DateTimeOffset day = new(DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(-2), TimeSpan.Zero);
        MovableClock clock = new(day.AddHours(22));
        KyberwareTestHost<KyberwareControlOptions> control =
            StartControl(replaceServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "conversions-platform");
        IRollupService rollups = control.Services.GetRequiredService<IRollupService>();

        // The conversion is older than the installation, so its hour has no install.
        await SendAsync(client, shop with { Platform = "unknown" }, "buyer", Conversion(5m, "EUR", day.AddHours(20.5)));
        clock.Now = day.AddHours(23.25);
        _ = await rollups.RunAsync(Ct);
        Assert.False(await ResolveAsync(client, shop, "buyer", new Click("unknown", clock.Now)));
        clock.Now = day.AddDays(1).AddMinutes(15);
        _ = await rollups.RunAsync(Ct);

        Assert.Equal("clicks 0, installs 1, conversions 1", await NumbersAsync(client, shop, Period(day, day.AddDays(1))));
        Assert.Equal(
            "clicks 0, installs 1, conversions 1", await NumbersAsync(client, shop, Period(day, day.AddDays(1)) + "&platform=android"));
    }

    /// <summary>An app can send each code of three letters as a currency, so its events must not decide how large a report is.</summary>
    [RequiresDockerFact]
    public async Task AKeyWithTooManyAmounts_KeepsTheRealCurrencies_AndThenTheLargestAmounts()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        using HttpClient client = control.CreateDirectClient();
        Shop shop = await SeedShopAsync(control, "amounts-many");
        Assert.True(await ResolveAsync(client, shop, "buyer-1", await ClickAsync(control, shop, hoursAgo: 3, "iOS")));
        Assert.True(await ResolveAsync(client, shop, "buyer-2", await ClickAsync(control, shop, hoursAgo: 2, "Android")));
        await SendAsync(client, shop, "buyer-1", Conversion(0.5m, "EUR"), Conversion(-0.25m, "CZK"));
        await SendAsync(client, shop, "buyer-2", Conversion(1m, "EUR"));
        Assert.Equal(300, await SendManyCurrenciesAsync("buyer-1", currencies: 300));

        using JsonDocument report = JsonDocument.Parse(await ReadTextAsync("breakdown?dimension=platform"));
        JsonElement[] rows = [.. report.RootElement.GetProperty("rows").EnumerateArray()];
        JsonElement ios = rows.Single(row => row.GetProperty("key").GetString() == "ios");
        JsonElement android = rows.Single(row => row.GetProperty("key").GetString() == "android");
        string[] currencies = [.. ios.GetProperty("values").EnumerateArray().Select(amount => amount.GetProperty("currency").GetString()!)];

        // The codes begin with Q, and the later ones have the larger amounts. No currency of ISO 4217 is one of them, except QAR.
        Assert.Equal(200, currencies.Length);
        Assert.Contains("EUR", currencies);
        Assert.Contains("CZK", currencies);
        Assert.Contains("QAR", currencies);
        Assert.Contains("QLN", currencies);
        Assert.DoesNotContain("QAA", currencies);
        Assert.True(ios.GetProperty("values_truncated").GetBoolean());
        Assert.False(android.TryGetProperty("values_truncated", out _));
        Assert.Contains("\r\nplatform,android,1,1,EUR=1.0000,\r\n", await ReadTextAsync("export?report=breakdown&dimension=platform"), StringComparison.Ordinal);
        Assert.EndsWith(",true\r\n", await ReadTextAsync("export?report=breakdown&dimension=platform"), StringComparison.Ordinal);

        async Task<string> ReadTextAsync(string path)
        {
            using HttpResponseMessage response = await shop.Key.GetAsync(client, "/api/v1/analytics/" + path, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            return await response.Content.ReadAsStringAsync(Ct);
        }
    }

    [RequiresDockerFact]
    public async Task AReportWithTooManyAmounts_KeepsEachKey_AndTheFirstAmountsOfEachOne()
    {
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        Shop shop = await SeedShopAsync(control, "amounts-most");
        const int Keys = 1_100;
        await SeedBuyersAsync(shop, Keys);
        Assert.Equal(Keys * 100, await SendManyCurrenciesAsync("many-%", currencies: 100));
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IReadOnlyList<BreakdownRow> rows = await control.Services.GetRequiredService<IClickAnalyticsStore>().GetBreakdownAsync(
            new AnalyticsQuery { TenantId = shop.TenantId, From = now.AddDays(-1), To = now, Limit = AnalyticsLimits.MaxExportRows },
            "referrer_host",
            Ct);

        Assert.Equal(Keys, rows.Count);
        Assert.Equal(AnalyticsLimits.MaxBreakdownAmounts, rows.Sum(row => row.Values.Count));
        Assert.All(rows, row => Assert.InRange(row.Values.Count, 90, 91));
        Assert.All(rows, row => Assert.True(row.ValuesTruncated));
    }

    /// <summary>Writes one conversion for each currency QAA, QAB, and so on, with a larger amount for each later one.</summary>
    private Task<int> SendManyCurrenciesAsync(string installs, int currencies) => Sql.ExecuteAsync(
        Database.DataSource,
        """
        INSERT INTO sdk_events (tenant_id, app_id, install_id, event_type, event_value, currency, occurred_at)
        SELECT ins.tenant_id, ins.app_id, ins.install_id, 'conversion', n + 1,
               'Q' || chr(65 + n / 26) || chr(65 + n % 26), now() - interval '1 minute'
        FROM installs AS ins, generate_series(0, $2 - 1) AS n
        WHERE ins.install_id LIKE $1
        """,
        [installs, currencies],
        Ct);

    /// <summary>Many installations, each attributed to a click from a website of its own.</summary>
    private async Task SeedBuyersAsync(Shop shop, int count) => _ = await Sql.ExecuteAsync(
        Database.DataSource,
        """
        WITH clicks AS (
            INSERT INTO click_events (click_id, tenant_id, link_id, occurred_at, decision, consent_mode, is_bot, referrer_host)
            SELECT 'many-' || n, $1, $2, now() - interval '1 hour', 'web', 'full', false, 'host-' || n || '.example'
            FROM generate_series(1, $3) AS n
            RETURNING click_id
        ),
        buyers AS (
            INSERT INTO installs (tenant_id, app_id, install_id, first_open_at, platform)
            SELECT $1, (SELECT id FROM apps WHERE tenant_id = $1), click_id, now(), 'android' FROM clicks
            RETURNING id, install_id
        )
        INSERT INTO attributions (tenant_id, install_id, click_id, link_id, match_type, confidence, matched_at)
        SELECT $1, id, install_id, $2, 'install_referrer', 1.00, now() FROM buyers
        """,
        [shop.TenantId, shop.LinkId, count],
        Ct);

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
            dimension,key,clicks,installs,values,values_truncated
            platform,android,1,0,,
            platform,ios,1,1,EUR=120.5000;unknown=3.0000,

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

    /// <summary>The numbers of the funnel. The totals and the buckets of the time series must have the same ones.</summary>
    private static async Task<string> NumbersAsync(HttpClient client, Shop shop, string query)
    {
        using JsonDocument funnel = await ReadAsync("funnels?" + query);
        string numbers = Numbers(funnel.RootElement);

        foreach (string grain in new[] { "hour", "day" })
        {
            using JsonDocument series = await ReadAsync($"timeseries?grain={grain}&{query}");
            JsonElement points = series.RootElement.GetProperty("points");
            Assert.Equal(numbers, Numbers(series.RootElement.GetProperty("totals")));
            Assert.Equal(numbers, $"clicks {Sum(points, "clicks")}, installs {Sum(points, "installs")}, conversions {Sum(points, "conversions")}");
        }

        return numbers;

        async Task<JsonDocument> ReadAsync(string report)
        {
            using HttpResponseMessage response = await shop.Key.GetAsync(client, "/api/v1/analytics/" + report, Ct);
            string body = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, body);

            return JsonDocument.Parse(body);
        }

        static string Numbers(JsonElement totals) =>
            $"clicks {totals.GetProperty("clicks")}, installs {totals.GetProperty("installs")}, conversions {totals.GetProperty("conversions")}";

        static long Sum(JsonElement points, string member) => points.EnumerateArray().Sum(point => point.GetProperty(member).GetInt64());
    }

    /// <summary>Lets the rollup count all events until now, and gives its rows numbers that no other source has.</summary>
    private async Task RunRollupAndMarkItAsync(KyberwareTestHost<KyberwareControlOptions> control)
    {
        _ = await control.Services.GetRequiredService<IRollupService>().RunAsync(Ct);

        foreach (string size in new[] { "hourly", "daily" })
        {
            Assert.Equal(
                1, await Sql.ExecuteAsync(Database.DataSource, $"UPDATE click_rollup_{size} SET clicks = clicks + 10", cancellationToken: Ct));
            Assert.Equal(
                1,
                await Sql.ExecuteAsync(
                    Database.DataSource,
                    $"""
                    UPDATE install_rollup_{size} SET conversions = conversions + 100
                    WHERE (bucket, link_id) = (SELECT bucket, link_id FROM install_rollup_{size} WHERE conversions > 0 ORDER BY bucket LIMIT 1)
                    """,
                    cancellationToken: Ct));
        }
    }

    /// <summary>One click, one installation and two conversions, all of them yesterday, so that also a daily rollup has them.</summary>
    private async Task<Yesterday> SellYesterdayAsync(KyberwareTestHost<KyberwareControlOptions> control, HttpClient client, Shop shop)
    {
        DateTimeOffset today = new(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
        Click click = await ClickAsync(control, shop, (DateTimeOffset.UtcNow - today.AddHours(-12)).TotalHours, "Android");
        Assert.True(await ResolveAsync(client, shop, "buyer", click));
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE installs SET first_open_at = $1", [click.OccurredAt.UtcDateTime.AddMinutes(1)], Ct);
        await SendAsync(
            client, shop, "buyer", Conversion(1m, "EUR", click.OccurredAt.AddHours(1)), Conversion(2m, "EUR", click.OccurredAt.AddHours(3)));

        return new Yesterday(Period(today.AddDays(-1), today), Period(today.AddDays(-1).AddMinutes(1), today.AddMinutes(-1)));
    }

    private async Task<Guid> CampaignAsync(Shop shop, string name) =>
        await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, $2) RETURNING id", [shop.TenantId, name], Ct);

    /// <summary>Sends events as an SDK does, and expects that the control plane stores each of them.</summary>
    private static async Task SendAsync(HttpClient client, Shop shop, string installId, params string[] events)
    {
        using HttpResponseMessage response = await shop.App.PostRawAsync(
            client,
            "/v1/events",
            $$"""{"install_id": "{{installId}}", "platform": "{{shop.Platform}}", "events": [{{string.Join(',', events)}}]}""",
            Ct);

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
               "install_id": "{{installId}}", "platform": "{{shop.Platform}}", "referrer": "dl_cid={{click.Id}}"}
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

    /// <param name="Period">The query for the whole day.</param>
    /// <param name="PeriodInMinutes">The same day without its first and its last minute. No rollup can answer for it.</param>
    private sealed record Yesterday(string Period, string PeriodInMinutes);

    private sealed record Shop(
        Guid TenantId, Guid DomainId, string Host, long LinkId, ControlCredentials Key, ControlCredentials App, string Platform = "android");
}
