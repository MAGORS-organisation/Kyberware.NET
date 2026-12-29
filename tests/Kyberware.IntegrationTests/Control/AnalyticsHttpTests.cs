using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Kyberware.Analytics.Postgres;
using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The analytics of the control plane through HTTP against a real PostgreSQL: the click and
/// install series, the breakdowns, the funnel and the
/// attribution quality panel computed from raw events, the same figures served from the rollups
/// after the rollup job has run, the CSV and Parquet exports, the live stream, the retention job
/// that drops expired partitions and forgets IP prefixes, and the whole-tenant export.
/// </summary>
/// <remarks>
/// Every test seeds its own tenant, so the figures asserted are exact rather than "at least".
/// The retention test is the one exception: partitions are a property of the table, not of a
/// tenant, so it asserts on its own rows and on the run ledger rather than on partition names.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class AnalyticsHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Analytics = "/api/v1/analytics";

    [RequiresDockerFact]
    public async Task TimeSeries_CountsClicksAndInstalls_LeavesBotsOutUnlessAsked_AndTotalsTheFunnel()
    {
        Fixture fixture = await SeedAsync("analytics-series");
        Seeded seeded = await SeedEventsAsync(fixture);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage hourly = await fixture.Key.GetAsync(client, Analytics + "/timeseries?grain=hour", Ct);
        Assert.Equal(HttpStatusCode.OK, hourly.StatusCode);
        using JsonDocument series = JsonDocument.Parse(await hourly.Content.ReadAsStringAsync(Ct));
        Assert.Equal("hour", series.RootElement.GetProperty("grain").GetString());
        Assert.Equal(2, SumOf(series.RootElement.GetProperty("points"), "clicks"));
        Assert.Equal(1, SumOf(series.RootElement.GetProperty("points"), "installs"));
        JsonElement totals = series.RootElement.GetProperty("totals");
        Assert.Equal(2, totals.GetProperty("clicks").GetInt64());
        Assert.Equal(1, totals.GetProperty("installs").GetInt64());
        Assert.Equal(1, totals.GetProperty("attributed").GetInt64());

        using HttpResponseMessage withBots = await fixture.Key.GetAsync(client, Analytics + "/timeseries?grain=day&include_bots=true", Ct);
        using JsonDocument daily = JsonDocument.Parse(await withBots.Content.ReadAsStringAsync(Ct));
        Assert.Equal("day", daily.RootElement.GetProperty("grain").GetString());
        Assert.Equal(3, SumOf(daily.RootElement.GetProperty("points"), "clicks"));

        using HttpResponseMessage oneLink = await fixture.Key.GetAsync(
            client,
            Analytics + "/timeseries?link_id=" + seeded.OtherLinkId.ToString(CultureInfo.InvariantCulture),
            Ct);
        using JsonDocument filtered = JsonDocument.Parse(await oneLink.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, SumOf(filtered.RootElement.GetProperty("points"), "clicks"));

        using HttpResponseMessage installs = await fixture.Key.GetAsync(client, Analytics + "/timeseries?platform=android", Ct);
        Assert.Equal(HttpStatusCode.OK, installs.StatusCode);
        using JsonDocument installSeries = JsonDocument.Parse(await installs.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, SumOf(installSeries.RootElement.GetProperty("points"), "installs"));

        // 1.0.0-b1 has one route for the series. Before, it had two, and both gave this answer.
        foreach (string before in new[] { "/clicks", "/installs" })
        {
            using HttpResponseMessage removed = await fixture.Key.GetAsync(client, Analytics + before, Ct);
            Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        }
    }

    [RequiresDockerFact]
    public async Task Breakdown_GroupsByPlatform_AndRefusesADimensionOffTheAllowlist()
    {
        Fixture fixture = await SeedAsync("analytics-breakdown");
        _ = await SeedEventsAsync(fixture);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.GetAsync(client, Analytics + "/breakdown?dimension=platform", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("platform", document.RootElement.GetProperty("dimension").GetString());
        Dictionary<string, long> clicksByKey = document.RootElement.GetProperty("rows")
            .EnumerateArray()
            .ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("clicks").GetInt64(), StringComparer.Ordinal);
        Assert.Equal(1, clicksByKey["ios"]);
        Assert.Equal(1, clicksByKey["android"]);
        Assert.Equal(2, clicksByKey.Values.Sum());

        // The bot click is seeded with an iOS user agent, so leaving bots out is not visible as a
        // missing "bot" row: it is visible as an iOS count of one instead of two. Asking for them
        // is what tells the two apart, and it is the only form of this assertion that can fail.
        using HttpResponseMessage withBots = await fixture.Key.GetAsync(client, Analytics + "/breakdown?dimension=platform&include_bots=true", Ct);
        using JsonDocument all = JsonDocument.Parse(await withBots.Content.ReadAsStringAsync(Ct));
        Dictionary<string, long> everything = all.RootElement.GetProperty("rows")
            .EnumerateArray()
            .ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("clicks").GetInt64(), StringComparer.Ordinal);
        Assert.Equal(2, everything["ios"]);
        Assert.Equal(3, everything.Values.Sum());

        // Grouping by a column the caller names is exactly the SQL injection surface a breakdown
        // has; anything off the allowlist is refused before a query is built.
        using HttpResponseMessage refused = await fixture.Key.GetAsync(client, Analytics + "/breakdown?dimension=tenant_id;drop", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("dimension", out _));
    }

    [RequiresDockerFact]
    public async Task Breakdown_ByAbBucket_HasTheNumbersOfTheBuckets_AndTheOldNameIsRefused()
    {
        Fixture fixture = await SeedAsync("analytics-buckets");
        _ = await SeedEventsAsync(fixture);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE click_events SET ab_bucket = 82 WHERE click_id = $1", [fixture.Tag + "-ios"], Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.GetAsync(client, Analytics + "/breakdown?dimension=ab_bucket", Ct);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("ab_bucket", document.RootElement.GetProperty("dimension").GetString());
        Assert.Equal(
            ["82 1 1", "unknown 1 0"],
            document.RootElement.GetProperty("rows").EnumerateArray().Select(
                row => row.GetProperty("key").GetString() + " " + row.GetProperty("clicks") + " " + row.GetProperty("installs")));

        // The keys were never the names of the variants, so the old name of the dimension is not known anymore.
        using HttpResponseMessage refused = await fixture.Key.GetAsync(client, Analytics + "/breakdown?dimension=ab_variant", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.EndsWith(
            ", campaign, ab_bucket.",
            Assert.Single(problem.RootElement.GetProperty("errors").GetProperty("dimension").EnumerateArray()).GetString(),
            StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Funnel_AndAttributionQuality_ComeFromTheSameEvents()
    {
        Fixture fixture = await SeedAsync("analytics-funnel");
        _ = await SeedEventsAsync(fixture);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage funnel = await fixture.Key.GetAsync(client, Analytics + "/funnels", Ct);
        Assert.Equal(HttpStatusCode.OK, funnel.StatusCode);
        using JsonDocument summary = JsonDocument.Parse(await funnel.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, summary.RootElement.GetProperty("clicks").GetInt64());
        Assert.Equal(1, summary.RootElement.GetProperty("installs").GetInt64());
        Assert.Equal(1, summary.RootElement.GetProperty("attributed").GetInt64());
        Assert.Equal(0, summary.RootElement.GetProperty("conversions").GetInt64());
        Assert.True(summary.RootElement.TryGetProperty("conversion_rate", out _));

        using HttpResponseMessage quality = await fixture.Key.GetAsync(client, Analytics + "/attribution-quality", Ct);
        Assert.Equal(HttpStatusCode.OK, quality.StatusCode);
        using JsonDocument panel = JsonDocument.Parse(await quality.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, panel.RootElement.GetProperty("deterministic").GetInt64());
        Assert.Equal(0, panel.RootElement.GetProperty("probabilistic").GetInt64());
        Assert.Equal(0, panel.RootElement.GetProperty("unmatched").GetInt64());
        JsonElement byMatchType = Assert.Single(panel.RootElement.GetProperty("by_match_type").EnumerateArray());
        Assert.Equal("install_referrer", byMatchType.GetProperty("match_type").GetString());
        Assert.Equal(1, byMatchType.GetProperty("count").GetInt64());
    }

    [RequiresDockerTheory]
    [InlineData("from=2026-02-01T00:00:00Z&to=2026-01-01T00:00:00Z", "from")]
    [InlineData("from=2020-01-01T00:00:00Z&to=2026-01-01T00:00:00Z", "from")]
    [InlineData("from=yesterday", "from")]
    [InlineData("link_id=abc", "link_id")]
    public async Task Queries_WithAnUnusableWindowOrFilter_AreValidationFailedOnTheField(string query, string field)
    {
        Fixture fixture = await SeedAsync("analytics-validation-" + field + query.Length.ToString(CultureInfo.InvariantCulture));
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.Key.GetAsync(client, Analytics + "/timeseries?" + query, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(field, out _), "no error recorded for " + field);
    }

    [RequiresDockerFact]
    public async Task AWrongValue_OrAParameterThatTheReportDoesNotUse_IsRefusedByItsName()
    {
        // Before, each of these gave a report with zeros, for a different period or with a part of the rows, or an internal error.
        Fixture fixture = await SeedAsync("analytics-strict");
        using HttpClient client = fixture.Host.CreateDirectClient();

        foreach ((string query, string name) in new (string, string)[]
        {
            ("/timeseries?platform=iphone", "platform"),
            ("/timeseries?country=SVK", "country"),
            ("/timeseries?grain=minute", "grain"),
            ("/timeseries?include_bots=1", "include_bots"),
            ("/timeseries?from=2026-02-01", "from"),
            ("/timeseries?to=0001-01-20T00:00:00Z", "to"),
            ("/timeseries?to=9999-12-31T23:59:59.9999999Z", "to"),
            ("/timeseries?to=9999-12-31T23:59:59.999999999Z", "to"),
            ("/timeseries?limit=5", "limit"),
            ("/funnels?grain=day", "grain"),
            ("/attribution-quality?country=SK", "country"),
            ("/attribution-quality?include_bots=true", "include_bots"),
            ("/breakdown?dimension=country&limit=0", "limit"),
            ("/breakdown?dimension=country&limit=5001", "limit"),
            ("/export?dimension=country", "dimension"),
            ("/export?report=timeseries&limit=5", "limit"),
            ("/export?report=breakdown&dimension=country&grain=day", "grain"),
            ("/export?report=breakdown&dimension=country&limit=100001", "limit"),
            ("/export?report=attribution_quality&country=SK", "country"),
            ("/export?report=attribution_quality&include_bots=false", "include_bots"),
            ("/stream?interval_seconds=1", "interval_seconds"),
            ("/stream?intervalSeconds=5", "intervalSeconds"),
        })
        {
            using HttpResponseMessage refused = await fixture.Key.GetAsync(client, Analytics + query, Ct);
            string body = await refused.Content.ReadAsStringAsync(Ct);

            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, query + ": " + body);
            using JsonDocument problem = JsonDocument.Parse(body);
            Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
            Assert.Equal(name, Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        }

        // The names of values ignore case, and an empty text is the same as an absent one.
        _ = await SeedEventsAsync(fixture);
        using HttpResponseMessage capital = await fixture.Key.GetAsync(client, Analytics + "/funnels?platform=IOS&country=", Ct);
        using JsonDocument funnel = JsonDocument.Parse(await capital.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, funnel.RootElement.GetProperty("clicks").GetInt64());
        using HttpResponseMessage empty = await fixture.Key.GetAsync(client, Analytics + "/export?report=attribution_quality&grain=&country=", Ct);
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);

        // The check and the framework read each form of a time that other languages write.
        using HttpResponseMessage precise = await fixture.Key.GetAsync(
            client, Analytics + "/funnels?from=2026-12-01T00:00:00.123456789Z&to=2026-12-24T18:00%2B01:00", Ct);
        Assert.Equal(HttpStatusCode.OK, precise.StatusCode);

        // Without an offset, a time is UTC. One of the two visits was in this hour.
        DateTimeOffset visit = DateTimeOffset.UtcNow.AddHours(-3);
        string period = string.Create(
            CultureInfo.InvariantCulture, $"from={visit.AddMinutes(-30):yyyy-MM-dd'T'HH:mm}&to={visit.AddMinutes(30):yyyy-MM-dd'T'HH:mm:ss}");
        using HttpResponseMessage utc = await fixture.Key.GetAsync(client, Analytics + "/funnels?" + period, Ct);
        using JsonDocument hour = JsonDocument.Parse(await utc.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, hour.RootElement.GetProperty("clicks").GetInt64());
    }

    [RequiresDockerFact]
    public async Task ABreakdownInAFile_HasAllRows_AlsoMoreThanTheReportCanHave()
    {
        Fixture fixture = await SeedAsync("analytics-many-rows");
        using HttpClient client = fixture.Host.CreateDirectClient();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO click_events (occurred_at, tenant_id, link_id, click_id, decision, consent_mode)
            SELECT now() - interval '1 hour', $1, 900000 + n, 'many-' || n, 'web', 'full' FROM generate_series(1, 5001) AS n
            """,
            [fixture.TenantId],
            Ct);

        using HttpResponseMessage file = await fixture.Key.GetAsync(client, Analytics + "/export?report=breakdown&dimension=link", Ct);
        string[] lines = (await file.Content.ReadAsStringAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // One line is the header. Before, a file without a limit had 500 rows, and no limit gave more than 5,000.
        Assert.Equal(5002, lines.Length);

        foreach ((string limit, int rows) in new[] { (string.Empty, 500), ("&limit=5000", 5000), ("&limit=1", 1) })
        {
            using HttpResponseMessage report = await fixture.Key.GetAsync(client, Analytics + "/breakdown?dimension=link" + limit, Ct);
            using JsonDocument document = JsonDocument.Parse(await report.Content.ReadAsStringAsync(Ct));
            Assert.Equal(rows, document.RootElement.GetProperty("rows").GetArrayLength());
        }
    }

    [RequiresDockerFact]
    public async Task Figures_AreTheCallersTenantsOnly_AViewerMayRead_AndNobodyElse()
    {
        Fixture fixture = await SeedAsync("analytics-scope");
        _ = await SeedEventsAsync(fixture);
        Guid otherTenant = await TestSeed.TenantAsync(Database, "analytics-scope-other", cancellationToken: Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, TestSeed.UniqueHost("analytics-scope-other"), cancellationToken: Ct);
        long theirLink = await TestSeed.LinkAsync(Database, otherTenant, otherDomain, "theirs", "https://example.com/", cancellationToken: Ct);
        for (int i = 0; i < 5; i++)
        {
            await TestSeed.ClickEventAsync(
                Database, otherTenant, theirLink, fixture.Tag + "-their-" + i.ToString(CultureInfo.InvariantCulture), DateTimeOffset.UtcNow.AddHours(-1), cancellationToken: Ct);
        }

        ControlCredentials viewer = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "viewer", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage asViewer = await viewer.GetAsync(client, Analytics + "/funnels", Ct);
        Assert.Equal(HttpStatusCode.OK, asViewer.StatusCode);
        using JsonDocument summary = JsonDocument.Parse(await asViewer.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, summary.RootElement.GetProperty("clicks").GetInt64());

        using HttpResponseMessage anonymous = await client.GetAsync(new Uri(Analytics + "/funnels", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Export_WritesCsvOrParquet_NamedAfterTheReportAndWindow()
    {
        Fixture fixture = await SeedAsync("analytics-export");
        _ = await SeedEventsAsync(fixture);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage csv = await fixture.Key.GetAsync(client, Analytics + "/export?report=timeseries&format=csv&grain=day", Ct);
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("kyberware-timeseries-", csv.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        Assert.EndsWith(".csv", csv.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        string[] lines = (await csv.Content.ReadAsStringAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length >= 2, "a header and at least one bucket");
        Assert.Contains("clicks", lines[0], StringComparison.Ordinal);

        using HttpResponseMessage parquet = await fixture.Key.GetAsync(client, Analytics + "/export?report=breakdown&dimension=platform&format=parquet", Ct);
        Assert.Equal(HttpStatusCode.OK, parquet.StatusCode);
        Assert.Equal("application/vnd.apache.parquet", parquet.Content.Headers.ContentType?.MediaType);
        byte[] bytes = await parquet.Content.ReadAsByteArrayAsync(Ct);
        Assert.True(bytes.Length > 8, "a Parquet file has a header and a footer");
        Assert.Equal("PAR1", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("PAR1", System.Text.Encoding.ASCII.GetString(bytes, bytes.Length - 4, 4));

        using HttpResponseMessage quality = await fixture.Key.GetAsync(client, Analytics + "/export?report=attribution-quality&format=csv", Ct);
        Assert.Equal(HttpStatusCode.OK, quality.StatusCode);
        Assert.Contains("install_referrer", await quality.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        using HttpResponseMessage unknown = await fixture.Key.GetAsync(client, Analytics + "/export?report=everything&format=csv", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync(Ct));
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("report", out _));

        using HttpResponseMessage otherFormat = await fixture.Key.GetAsync(client, Analytics + "/export?report=timeseries&format=xlsx", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, otherFormat.StatusCode);
        using JsonDocument refused = JsonDocument.Parse(await otherFormat.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, refused.RootElement.GetProperty("type").GetString());
        Assert.True(refused.RootElement.GetProperty("errors").TryGetProperty("format", out _));
    }

    [RequiresDockerFact]
    public async Task Stream_SendsTheFunnelAsAServerSentEvent()
    {
        Fixture fixture = await SeedAsync("analytics-stream");
        _ = await SeedEventsAsync(fixture);
        using HttpClient client = fixture.Host.CreateDirectClient();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(Analytics + "/stream?interval_seconds=2", UriKind.Relative));
        request.Headers.Add(KyberwareKeyAuthenticationOptions.ApiKeyHeader, fixture.Key.Token);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token);
        using StreamReader reader = new(body);
        string? data = null;

        while (await reader.ReadLineAsync(timeout.Token) is string line)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                data = line["data:".Length..].Trim();
                break;
            }
        }

        Assert.NotNull(data);
        using JsonDocument first = JsonDocument.Parse(data);
        Assert.Equal(2, first.RootElement.GetProperty("clicks").GetInt64());
        Assert.Equal(1, first.RootElement.GetProperty("installs").GetInt64());
    }

    [RequiresDockerFact]
    public async Task Rollups_AggregateTheRawEvents_AndAnAlignedQueryIsServedFromThem()
    {
        Fixture fixture = await SeedAsync("analytics-rollups");
        Seeded seeded = await SeedEventsAsync(fixture);
        using HttpClient client = fixture.Host.CreateDirectClient();
        IRollupService rollups = fixture.Host.Services.GetRequiredService<IRollupService>();

        RollupRunResult run = await rollups.RunAsync(Ct);

        Assert.True(run.DidWork, "the first run has the whole window to aggregate");
        Assert.True(run.ClickRowsHourly >= 1, "the seeded clicks produce hourly rollup rows");
        Assert.Equal(
            2L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT coalesce(sum(clicks), 0)::bigint FROM click_rollup_hourly WHERE tenant_id = $1 AND is_bot = false",
                [fixture.TenantId],
                Ct));
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM analytics_rollup_state WHERE name = 'click_rollup_hourly' AND covered_through >= $1",
                [seeded.AlignedTo],
                Ct));

        // A second run re-aggregates only the overlap window behind the high-water mark, so that
        // late events are counted; the upsert leaves the figures exactly where they were.
        RollupRunResult again = await rollups.RunAsync(Ct);
        Assert.True(again.HourlyThrough >= run.HourlyThrough, "the high-water mark never moves back");
        Assert.Equal(
            2L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT coalesce(sum(clicks), 0)::bigint FROM click_rollup_hourly WHERE tenant_id = $1 AND is_bot = false",
                [fixture.TenantId],
                Ct));

        // The rollup and the raw events agree on this tenant, so an assertion on the figure alone
        // would pass whichever path answered. Make them disagree: from here a 12 can only have come
        // from the rollup and a 2 can only have come from the raw events.
        int poisoned = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE click_rollup_hourly SET clicks = clicks + 10 WHERE tenant_id = $1 AND is_bot = false",
            [fixture.TenantId],
            Ct);

        // The two clicks are an hour apart, so they sit in a row each; the figure to expect is
        // whatever the rollup now holds, and it is not the figure the raw events hold.
        Assert.True(poisoned > 0, "the rollup holds no row for this tenant, so nothing was aggregated");
        long fromRollup = 2 + (10 * poisoned);

        string window = string.Create(
            CultureInfo.InvariantCulture,
            $"from={seeded.AlignedFrom:yyyy-MM-dd'T'HH:mm:ss'Z'}&to={seeded.AlignedTo:yyyy-MM-dd'T'HH:mm:ss'Z'}");
        using HttpResponseMessage aligned = await fixture.Key.GetAsync(client, Analytics + "/timeseries?grain=hour&" + window, Ct);
        Assert.Equal(HttpStatusCode.OK, aligned.StatusCode);
        using JsonDocument series = JsonDocument.Parse(await aligned.Content.ReadAsStringAsync(Ct));
        Assert.Equal(fromRollup, SumOf(series.RootElement.GetProperty("points"), "clicks"));

        using HttpResponseMessage breakdown = await fixture.Key.GetAsync(client, Analytics + "/breakdown?dimension=platform&" + window, Ct);
        using JsonDocument rows = JsonDocument.Parse(await breakdown.Content.ReadAsStringAsync(Ct));
        Assert.Equal(fromRollup, SumOf(rows.RootElement.GetProperty("rows"), "clicks"));

        // A window the rollup does not reach back to. One pass aggregates at most
        // Kyberware:Analytics:RollupMaxWindowHours, so a click from ten days ago was never aggregated,
        // and the rollup holds no row for that day — which reads as a zero rather than as an
        // absence. The recorded lower bound is what sends this query to the raw events instead, so
        // it answers with the one click that is really there.
        DateTimeOffset oldDay = DateTimeOffset.UtcNow.AddDays(-10);
        DateTimeOffset oldFrom = new(oldDay.Year, oldDay.Month, oldDay.Day, 0, 0, 0, TimeSpan.Zero);
        await TestSeed.ClickEventAsync(
            Database, fixture.TenantId, seeded.LinkId, fixture.Tag + "-old", oldFrom.AddHours(9), cancellationToken: Ct);

        string oldWindow = string.Create(
            CultureInfo.InvariantCulture,
            $"from={oldFrom:yyyy-MM-dd'T'HH:mm:ss'Z'}&to={oldFrom.AddDays(1):yyyy-MM-dd'T'HH:mm:ss'Z'}");
        using HttpResponseMessage older = await fixture.Key.GetAsync(client, Analytics + "/timeseries?grain=day&" + oldWindow, Ct);
        Assert.Equal(HttpStatusCode.OK, older.StatusCode);
        using JsonDocument beyond = JsonDocument.Parse(await older.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, SumOf(beyond.RootElement.GetProperty("points"), "clicks"));
    }

    [RequiresDockerFact]
    public async Task Rollups_MarkADomainWithItsFirstClick_AndFillInEarlierOnes()
    {
        Fixture fixture = await SeedAsync("analytics-first-click");
        (Guid quiet, _) = await SeedDomainWithLinkAsync(fixture, "analytics-first-click-quiet");
        (Guid upgraded, long upgradedLink) = await SeedDomainWithLinkAsync(fixture, "analytics-first-click-upgraded");
        (Guid returned, long returnedLink) = await SeedDomainWithLinkAsync(fixture, "analytics-first-click-returned");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "used", "https://example.com/", cancellationToken: Ct);
        IRollupService rollups = fixture.Host.Services.GetRequiredService<IRollupService>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset hour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);

        // A release without the marks counted this click, and its event is deleted already. Only the rollup is left.
        await SeedRollupAsync(fixture, upgradedLink, hour.AddDays(-20));
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, fixture.Tag + "-second", hour.AddHours(-4).AddMinutes(5), cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, fixture.Tag + "-first", hour.AddHours(-5).AddMinutes(25), cancellationToken: Ct);

        _ = await rollups.RunAsync(Ct);

        Assert.Equal(hour.AddHours(-5).UtcDateTime, await FirstClickAsync(fixture.DomainId));
        Assert.Equal(hour.AddDays(-20).UtcDateTime, await FirstClickAsync(upgraded));
        Assert.Null(await FirstClickAsync(quiet));
        Assert.Null(await FirstClickAsync(returned));

        // The next pass reads only the last hours. It sees a later click of the domain, and not the first one.
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, fixture.Tag + "-later", hour.AddHours(-2).AddMinutes(9), cancellationToken: Ct);

        _ = await rollups.RunAsync(Ct);

        Assert.Equal(hour.AddHours(-5).UtcDateTime, await FirstClickAsync(fixture.DomainId));

        // The operator went back to that release for a while. It counted a click and did not touch the marks.
        await SeedRollupAsync(fixture, returnedLink, hour.AddDays(-20));
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE analytics_rollup_state SET covered_through = now() - interval '25 days' WHERE name = 'domain_first_click'",
            cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, fixture.Tag + "-late", hour.AddHours(-2).AddMinutes(5), cancellationToken: Ct);

        _ = await rollups.RunAsync(Ct);

        Assert.Equal(hour.AddHours(-5).UtcDateTime, await FirstClickAsync(fixture.DomainId));
        Assert.Equal(hour.AddDays(-20).UtcDateTime, await FirstClickAsync(returned));
        Assert.Null(await FirstClickAsync(quiet));
    }

    /// <summary>
    /// The first pass can come long after the first event, for example after a change from the ClickHouse provider.
    /// Retention trusts the watermark, so an event that no pass counted must not be behind it.
    /// </summary>
    [RequiresDockerFact]
    public async Task Rollups_ThatStartLate_CountEveryStoredEvent_BeforeRetentionDeletesIt()
    {
        Fixture fixture = await SeedAsync(
            "analytics-late-start",
            settings => settings["Kyberware:Privacy:Retention:RawDays"] = "30");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "late", "https://example.com/", cancellationToken: Ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset today = new(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, "45-days", today.AddDays(-45).AddHours(9.5), cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, "35-days", today.AddDays(-35).AddHours(9.5), cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, "3-hours", now.AddHours(-3), cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO sdk_events (occurred_at, tenant_id, app_id, install_id, event_type)
            VALUES ($1, $2, gen_random_uuid(), 'late', 'conversion')
            """,
            [today.AddDays(-46).AddHours(9.5).UtcDateTime, fixture.TenantId],
            Ct);
        IRollupService rollups = fixture.Host.Services.GetRequiredService<IRollupService>();
        IRetentionService retention = fixture.Host.Services.GetRequiredService<IRetentionService>();

        // One pass reads one window. Both old days are expired, but only the day that is counted may go.
        RollupRunResult pass = await rollups.RunAsync(Ct);
        _ = await retention.RunAsync(Ct);

        Assert.Equal(
            ["3-hours", "35-days"],
            await Sql.StringsAsync(Database.DataSource, "SELECT click_id FROM click_events ORDER BY click_id", cancellationToken: Ct));
        Assert.Equal(today.AddDays(-45).AddHours(9).UtcDateTime, await FirstClickAsync(fixture.DomainId));

        for (int more = 0; pass.HourlyThrough < now.AddHours(-2) && more < 10; more++)
        {
            pass = await rollups.RunAsync(Ct);
        }

        _ = await retention.RunAsync(Ct);

        Assert.Equal(
            ["3-hours"],
            await Sql.StringsAsync(Database.DataSource, "SELECT click_id FROM click_events", cancellationToken: Ct));
        Assert.Equal(
            "clicks 3, conversions 1",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                """
                SELECT 'clicks ' || (SELECT sum(clicks) FROM click_rollup_hourly)
                    || ', conversions ' || (SELECT sum(conversions) FROM install_rollup_hourly)
                """,
                cancellationToken: Ct));

        // The reports still have the clicks whose events are gone.
        using HttpClient client = fixture.Host.CreateDirectClient();
        string window = string.Create(
            CultureInfo.InvariantCulture,
            $"from={today.AddDays(-45):yyyy-MM-dd'T'HH:mm:ss'Z'}&to={today.AddDays(-30):yyyy-MM-dd'T'HH:mm:ss'Z'}");
        using HttpResponseMessage report = await fixture.Key.GetAsync(client, Analytics + "/timeseries?grain=day&" + window, Ct);
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        using JsonDocument series = JsonDocument.Parse(await report.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, SumOf(series.RootElement.GetProperty("points"), "clicks"));
    }

    /// <summary>
    /// Up to 1.0.0-a3, one short link with two campaigns on one day stopped the rollups of all tenants. No later pass stored
    /// anything, and retention kept all events. The next passes must do all these days. They do the hours faster than the
    /// days, so retention also deletes the events of a day that has no daily row yet.
    /// </summary>
    [RequiresDockerFact]
    public async Task Rollups_ThatFailedForWeeks_CountEachDay_AndRetentionDeletesTheOldEvents()
    {
        DateTimeOffset today = new(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
        DateTimeOffset first = today.AddDays(-41);
        MovableClock clock = new(first.AddHours(11.25));
        Fixture fixture = await SeedAsync(
            "analytics-failed", settings => settings["Kyberware:Privacy:Retention:RawDays"] = "30", clock);
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "moved", "https://example.com/", cancellationToken: Ct);
        IRollupService rollups = fixture.Host.Services.GetRequiredService<IRollupService>();
        IRetentionService retention = fixture.Host.Services.GetRequiredService<IRetentionService>();

        // Two clicks on the first day, and one on each day after it.
        foreach (int hour in Enumerable.Range(1, 40).Select(day => (day * 24) + 9).Prepend(12).Prepend(6))
        {
            await TestSeed.ClickEventAsync(
                Database, fixture.TenantId, linkId, string.Create(CultureInfo.InvariantCulture, $"hour-{hour}"), first.AddHours(hour + 0.2), cancellationToken: Ct);
        }

        _ = await rollups.RunAsync(Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            WITH winter AS (INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Winter') RETURNING id)
            UPDATE links SET campaign_id = winter.id FROM winter WHERE links.id = $2
            """,
            [fixture.TenantId, linkId],
            Ct);
        clock.Now = first.AddHours(23.25);
        _ = await rollups.RunAsync(Ct);
        Assert.Equal(
            ["6 without a campaign", "12 with a campaign"],
            await Sql.StringsAsync(
                Database.DataSource,
                """
                SELECT extract(hour FROM bucket AT TIME ZONE 'UTC') || CASE WHEN campaign_id IS NULL THEN ' without' ELSE ' with' END || ' a campaign'
                FROM click_rollup_hourly ORDER BY bucket
                """,
                cancellationToken: Ct));

        // Each pass of the next 40 days failed, so the database is as the last good pass left it.
        clock.Now = today.AddHours(1);
        _ = await retention.RunAsync(Ct);
        Assert.Equal(42L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM click_events", cancellationToken: Ct));

        List<string> deletedBeforeTheirDay = [];

        for (DateTimeOffset done = first; done < today;)
        {
            RollupRunResult pass = await rollups.RunAsync(Ct);
            Assert.True(pass.DailyThrough > done, "each pass must do more days");
            done = pass.DailyThrough;
            _ = await retention.RunAsync(Ct);
            deletedBeforeTheirDay.AddRange(await Sql.StringsAsync(
                Database.DataSource,
                """
                SELECT h.bucket::text FROM click_rollup_hourly AS h
                WHERE NOT EXISTS (SELECT FROM click_events AS e WHERE date_trunc('hour', e.occurred_at) = h.bucket)
                  AND NOT EXISTS (SELECT FROM click_rollup_daily AS d WHERE d.bucket = date_trunc('day', h.bucket, 'UTC'))
                """,
                cancellationToken: Ct));
        }

        Assert.NotEmpty(deletedBeforeTheirDay);
        Assert.Equal(
            "41 days with 42 clicks",
            await Sql.ScalarAsync<string>(
                Database.DataSource, "SELECT count(DISTINCT bucket) || ' days with ' || sum(clicks) || ' clicks' FROM click_rollup_daily", cancellationToken: Ct));
        Assert.Equal(
            30L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM click_events", cancellationToken: Ct));

        using HttpClient client = fixture.Host.CreateDirectClient();
        string window = string.Create(
            CultureInfo.InvariantCulture, $"from={first:yyyy-MM-dd'T'HH:mm:ss'Z'}&to={today:yyyy-MM-dd'T'HH:mm:ss'Z'}");
        using HttpResponseMessage report = await fixture.Key.GetAsync(client, Analytics + "/timeseries?grain=day&" + window, Ct);
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        using JsonDocument series = JsonDocument.Parse(await report.Content.ReadAsStringAsync(Ct));
        Assert.Equal(
            [2, .. Enumerable.Repeat(1L, 40)],
            series.RootElement.GetProperty("points").EnumerateArray().Select(static point => point.GetProperty("clicks").GetInt64()));
    }

    /// <summary>
    /// A pass counts the last hours before its watermark again. When the job stood still for longer than RawDays, retention can
    /// have deleted the events of these hours, and a second count would find the installs without their conversions.
    /// </summary>
    [RequiresDockerFact]
    public async Task Rollups_ThatStoodStillForWeeks_KeepTheConversions_WhoseEventsAreDeleted()
    {
        DateTimeOffset day = new(DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(-41), TimeSpan.Zero);
        MovableClock clock = new(day.AddHours(25.25));
        Fixture fixture = await SeedAsync(
            "analytics-stopped", settings => settings["Kyberware:Privacy:Retention:RawDays"] = "30", clock);
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "stopped", "https://example.com/", cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, fixture.TenantId, fixture.DomainId, "android", "sk.example.stopped", cancellationToken: Ct);
        _ = await TestSeed.InstallAsync(Database, fixture.TenantId, appId, "organic", cancellationToken: Ct);
        Guid matchedLater = await TestSeed.InstallAsync(Database, fixture.TenantId, appId, "matched-later", "ios", Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE installs SET first_open_at = $1", [day.AddHours(22.5).UtcDateTime], Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO sdk_events (occurred_at, tenant_id, app_id, install_id, event_type) SELECT $1, tenant_id, app_id, install_id, 'conversion' FROM installs",
            [day.AddHours(22.6).UtcDateTime],
            Ct);
        IRollupService rollups = fixture.Host.Services.GetRequiredService<IRollupService>();

        _ = await rollups.RunAsync(Ct);
        Assert.Equal(["hour 2 2", "day 2 2"], await InstallsAndConversionsAsync());

        _ = await TestSeed.AttributionAsync(Database, fixture.TenantId, matchedLater, clickId: null, linkId, "direct_open", cancellationToken: Ct);
        clock.Now = day.AddDays(41);
        _ = await fixture.Host.Services.GetRequiredService<IRetentionService>().RunAsync(Ct);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events", cancellationToken: Ct));

        _ = await rollups.RunAsync(Ct);

        Assert.Equal(["hour 2 2", "day 2 2"], await InstallsAndConversionsAsync());

        Task<IReadOnlyList<string>> InstallsAndConversionsAsync() => Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT 'hour ' || sum(installs) || ' ' || sum(conversions) FROM install_rollup_hourly
            UNION ALL SELECT 'day ' || sum(installs) || ' ' || sum(conversions) FROM install_rollup_daily
            """,
            cancellationToken: Ct);
    }

    /// <summary>
    /// After a stop of some weeks, a pass counts a complete week. For 50 million clicks per month, this took 135 seconds with
    /// the limits of the Compose file. With the time limit of a report, no such pass ends, and each one starts at the same hour.
    /// </summary>
    [RequiresDockerFact]
    public async Task ARollupPass_CanTakeLongerThanAReport()
    {
        Fixture fixture = await SeedAsync("analytics-slow", settings => settings["Kyberware:Analytics:CommandTimeoutSeconds"] = "3");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "slow", "https://example.com/", cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, "slow", DateTimeOffset.UtcNow.AddHours(-5), cancellationToken: Ct);
        Task<RollupRunResult> pass;

        await using (NpgsqlConnection other = await Database.OpenAsync(Ct))
        await using (NpgsqlTransaction transaction = await other.BeginTransactionAsync(Ct))
        {
            await using NpgsqlCommand holdBack = new("LOCK TABLE click_rollup_hourly IN SHARE MODE", other, transaction);
            _ = await holdBack.ExecuteNonQueryAsync(Ct);
            pass = fixture.Host.Services.GetRequiredService<IRollupService>().RunAsync(Ct);
            _ = await Task.WhenAny(pass, Task.Delay(TimeSpan.FromSeconds(6), Ct));
        }

        Assert.Equal(1, (await pass).ClickRowsHourly);
    }

    /// <summary>
    /// An operator can make the window smaller or the overlap longer. Each pass must still end later than the one before it.
    /// Otherwise the statistics end there, and retention keeps each later event.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(24, 3)]
    [InlineData(2, 3)]
    [InlineData(168, 168)]
    public async Task Rollups_ReachThePresent_WithAShortWindowAndWithALongOverlap(int windowHours, int overlapHours)
    {
        DateTimeOffset today = new(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
        MovableClock clock = new(today.AddDays(-3).AddHours(1.25));
        Fixture fixture = await SeedAsync(
            "analytics-window",
            settings =>
            {
                settings["Kyberware:Analytics:RollupMaxWindowHours"] = windowHours.ToString(CultureInfo.InvariantCulture);
                settings["Kyberware:Analytics:RollupOverlapHours"] = overlapHours.ToString(CultureInfo.InvariantCulture);
            },
            clock);
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "window", "https://example.com/", cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, "window", today.AddDays(-1).AddHours(9), cancellationToken: Ct);
        IRollupService rollups = fixture.Host.Services.GetRequiredService<IRollupService>();
        RollupRunResult pass = await rollups.RunAsync(Ct);
        clock.Now = today.AddHours(1.25);
        (DateTimeOffset, DateTimeOffset) present = (today.AddHours(1), today);

        // Three days are missing, and each pass does at least one hour more.
        for (int more = 0; (pass.HourlyThrough, pass.DailyThrough) != present && more < 3 * 24; more++)
        {
            pass = await rollups.RunAsync(Ct);
        }

        Assert.Equal(present, (pass.HourlyThrough, pass.DailyThrough));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT sum(clicks)::bigint FROM click_rollup_daily", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task Retention_ForgetsIpPrefixes_DropsExpiredDays_AndKeepsALedger()
    {
        Fixture fixture = await SeedAsync(
            "analytics-retention",
            settings =>
            {
                settings["Kyberware:Privacy:Retention:RawDays"] = "30";
                settings["Kyberware:Privacy:Retention:IpPrefixDays"] = "1";
            });
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "kept", "https://example.com/", cancellationToken: Ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string recent = fixture.Tag + "-recent";
        string expired = fixture.Tag + "-expired";
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, recent, now.AddDays(-2), ipPrefix: "203.0.113.0/24", cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, expired, now.AddDays(-45), ipPrefix: "198.51.100.0/24", cancellationToken: Ct);
        IRetentionService retention = fixture.Host.Services.GetRequiredService<IRetentionService>();

        // The last of the next days is missing, as after each midnight.
        string next = string.Create(CultureInfo.InvariantCulture, $"click_events_p{now.AddDays(7):yyyyMMdd}");
        _ = await Sql.ExecuteAsync(Database.DataSource, "DROP TABLE IF EXISTS " + next, cancellationToken: Ct);

        // First run, before any rollup: raw events are the only copy of what the rollups have not
        // read, so with no watermark nothing is dropped. The run's partition maintenance makes the
        // missing day, gives the stranded days partitions of their own, and prefixes older than a day go.
        RetentionRunResult first = await retention.RunAsync(Ct);
        Assert.True(await Sql.RelationExistsAsync(Database.DataSource, next, Ct));
        Assert.True(await Sql.RelationExistsAsync(
            Database.DataSource, string.Create(CultureInfo.InvariantCulture, $"click_events_p{now.AddDays(-45):yyyyMMdd}"), Ct));
        Assert.Equal(RetentionRunResult.StatusOk, first.Status);
        Assert.False(first.DryRun);
        Assert.Equal(30, first.RawDays);
        Assert.Equal(1, first.IpPrefixDays);
        Assert.True(first.RowsAnonymised >= 2, "both seeded prefixes are older than a day");
        Assert.Null(await Sql.ScalarAsync<string>(Database.DataSource, "SELECT host(ip_prefix) FROM click_events WHERE click_id = $1", [recent], Ct));

        // The rollup now writes the watermark. It runs partition maintenance itself, so in
        // production (rollup before retention) the expired day is already in its own partition
        // when retention runs; here the order is kept apart so each run has one thing to prove.
        _ = await fixture.Host.Services.GetRequiredService<IRollupService>().RunAsync(Ct);

        // Second run: the day the expired click was moved into is older than the raw window and
        // is detached and dropped; the recent day stays.
        RetentionRunResult second = await retention.RunAsync(Ct);
        Assert.Equal(RetentionRunResult.StatusOk, second.Status);
        Assert.NotEmpty(second.PartitionsDropped);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM click_events WHERE click_id = $1", [expired], Ct));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM click_events WHERE click_id = $1", [recent], Ct));

        Assert.Equal(
            2L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM analytics_retention_runs WHERE id = ANY($1)",
                [new[] { first.Id, second.Id }],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Retention_HoldsTheDropBack_WhileTheRollupsHaveNotCaughtUp()
    {
        Fixture fixture = await SeedAsync(
            "analytics-retention-held",
            settings => settings["Kyberware:Privacy:Retention:RawDays"] = "30");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "held", "https://example.com/", cancellationToken: Ct);
        string clickId = fixture.Tag + "-held";
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, clickId, DateTimeOffset.UtcNow.AddDays(-45), cancellationToken: Ct);
        IRetentionService retention = fixture.Host.Services.GetRequiredService<IRetentionService>();

        // The first run gives the stranded day a partition of its own; it drops nothing yet.
        _ = await retention.RunAsync(Ct);

        // No hourly watermark: the rollups have never read that day. The partition is old enough
        // to drop and would be dropped without the guard, taking with it the only copy of events
        // nothing has aggregated. The rollup state is global to the database, which is why the
        // test writes it rather than arranging it; the tests of this class run one after another.
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "DELETE FROM analytics_rollup_state WHERE name = ANY($1)",
            [new[] { "click_rollup_hourly", "install_rollup_hourly" }],
            Ct);

        RetentionRunResult held = await retention.RunAsync(Ct);

        Assert.Equal(RetentionRunResult.StatusOk, held.Status);
        Assert.Empty(held.PartitionsDropped);
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM click_events WHERE click_id = $1", [clickId], Ct));
    }

    /// <summary>The ledger proves what a run deleted. For example, pg_partman can drop a partition of the list first.</summary>
    [RequiresDockerFact]
    public async Task Retention_DoesNotRecordAPartitionThatWasGoneAlready()
    {
        Fixture fixture = await SeedAsync(
            "analytics-retention-gone",
            settings => settings["Kyberware:Privacy:Retention:RawDays"] = "30");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "gone", "https://example.com/", cancellationToken: Ct);
        DateTimeOffset expired = DateTimeOffset.UtcNow.AddDays(-45);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, fixture.Tag + "-gone", expired, cancellationToken: Ct);
        _ = await fixture.Host.Services.GetRequiredService<IRollupService>().RunAsync(Ct);

        // The answer of the function for a partition that does not exist.
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            CREATE TABLE asked (partition_name text);
            CREATE OR REPLACE FUNCTION kyberware_event_partition_drop(p_parent text, p_partition text) RETURNS boolean LANGUAGE sql
            SECURITY DEFINER AS 'INSERT INTO asked VALUES (p_partition); SELECT false';
            """,
            cancellationToken: Ct);

        RetentionRunResult run = await fixture.Host.Services.GetRequiredService<IRetentionService>().RunAsync(Ct);

        Assert.Equal(RetentionRunResult.StatusOk, run.Status);
        Assert.Empty(run.PartitionsDropped);
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"click_events_p{expired:yyyyMMdd}"),
            await Sql.StringsAsync(Database.DataSource, "SELECT partition_name FROM asked", cancellationToken: Ct));
    }

    /// <summary>A backup reads the event tables for a long time. The run then leaves the partitions to the next one, and does the rest.</summary>
    [RequiresDockerFact]
    public async Task Retention_WhileABackupReadsTheEvents_StillForgetsIpPrefixes()
    {
        Fixture fixture = await SeedAsync(
            "analytics-retention-backup",
            settings => settings["Kyberware:Privacy:Retention:IpPrefixDays"] = "1");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "backup", "https://example.com/", cancellationToken: Ct);
        DateTimeOffset clicked = DateTimeOffset.UtcNow.AddDays(-3);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, fixture.Tag + "-backup", clicked, ipPrefix: "203.0.113.0/24", cancellationToken: Ct);
        string partition = string.Create(CultureInfo.InvariantCulture, $"click_events_p{clicked:yyyyMMdd}");
        IRetentionService retention = fixture.Host.Services.GetRequiredService<IRetentionService>();

        await using (NpgsqlConnection backup = await Database.OpenAsync(Ct))
        await using (NpgsqlTransaction snapshot = await backup.BeginTransactionAsync(Ct))
        {
            await using NpgsqlCommand read = new("LOCK TABLE click_events IN ACCESS SHARE MODE", backup, snapshot);
            _ = await read.ExecuteNonQueryAsync(Ct);

            RetentionRunResult during = await retention.RunAsync(Ct);

            Assert.Equal(RetentionRunResult.StatusOk, during.Status);
            Assert.Equal(1, during.RowsAnonymised);
            Assert.False(await Sql.RelationExistsAsync(Database.DataSource, partition, Ct));
        }

        _ = await retention.RunAsync(Ct);

        Assert.True(await Sql.RelationExistsAsync(Database.DataSource, partition, Ct));
    }

    /// <summary>
    /// A drop waits until the backup ends, and each writer of events waits behind the drop. An edge node discards a batch of
    /// clicks that waits for 10 seconds, so the drop must give up before that, and the next run does it.
    /// </summary>
    [RequiresDockerFact]
    public async Task Retention_WhileABackupReadsTheEvents_DoesNotHoldBackTheClicks()
    {
        Fixture fixture = await SeedAsync(
            "analytics-retention-drop",
            settings => settings["Kyberware:Privacy:Retention:RawDays"] = "30");
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "drop", "https://example.com/", cancellationToken: Ct);
        DateTimeOffset expired = DateTimeOffset.UtcNow.AddDays(-32);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, "expired", expired, cancellationToken: Ct);
        IRollupService rollups = fixture.Host.Services.GetRequiredService<IRollupService>();

        while ((await rollups.RunAsync(Ct)).HourlyThrough < expired.AddDays(2))
        {
        }

        IRetentionService retention = fixture.Host.Services.GetRequiredService<IRetentionService>();
        string partition = string.Create(CultureInfo.InvariantCulture, $"click_events_p{expired:yyyyMMdd}");

        await using (NpgsqlConnection backup = await Database.OpenAsync(Ct))
        await using (NpgsqlTransaction snapshot = await backup.BeginTransactionAsync(Ct))
        {
            await using NpgsqlCommand read = new("LOCK TABLE click_events IN ACCESS SHARE MODE", backup, snapshot);
            _ = await read.ExecuteNonQueryAsync(Ct);
            Task<RetentionRunResult> during = retention.RunAsync(Ct);
            await Eventually.TrueAsync(
                async () => await Sql.ScalarAsync<long>(
                    Database.DataSource,
                    "SELECT count(*) FROM pg_locks WHERE relation = 'click_events'::regclass AND NOT granted",
                    cancellationToken: Ct) == 1,
                "the drop that waits for the backup",
                Ct);
            long started = Stopwatch.GetTimestamp();

            await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, "new", DateTimeOffset.UtcNow, cancellationToken: Ct);

            Assert.InRange(Stopwatch.GetElapsedTime(started), TimeSpan.Zero, TimeSpan.FromSeconds(9));
            Assert.Equal(RetentionRunResult.StatusOk, (await during).Status);
            Assert.True(await Sql.RelationExistsAsync(Database.DataSource, partition, Ct));
        }

        Assert.Contains(partition, (await retention.RunAsync(Ct)).PartitionsDropped);
    }

    [RequiresDockerFact]
    public async Task Retention_InDryRun_ReportsWithoutChangingAnything()
    {
        Fixture fixture = await SeedAsync(
            "analytics-retention-dry",
            settings =>
            {
                settings["Kyberware:Privacy:Retention:IpPrefixDays"] = "1";
                settings["Kyberware:Privacy:Retention:DryRun"] = "true";
            });
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "dry", "https://example.com/", cancellationToken: Ct);
        string clickId = fixture.Tag + "-dry";
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, clickId, DateTimeOffset.UtcNow.AddDays(-2), ipPrefix: "203.0.113.0/24", cancellationToken: Ct);
        IRetentionService retention = fixture.Host.Services.GetRequiredService<IRetentionService>();

        RetentionRunResult result = await retention.RunAsync(Ct);

        Assert.Equal(RetentionRunResult.StatusDryRun, result.Status);
        Assert.True(result.DryRun);
        Assert.Equal(0, result.RowsAnonymised);
        Assert.Empty(result.PartitionsDropped);
        Assert.Equal(
            "203.0.113.0",
            await Sql.ScalarAsync<string>(Database.DataSource, "SELECT host(ip_prefix) FROM click_events WHERE click_id = $1", [clickId], Ct));
    }

    [RequiresDockerFact]
    public async Task TenantExport_IsAZipOfNdjsonPerEntity_WithAManifest_ForTheOwnerOnly()
    {
        Fixture fixture = await SeedAsync("analytics-tenant-export");
        Seeded seeded = await SeedEventsAsync(fixture);
        ControlCredentials admin = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "admin", Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage forbidden = await admin.GetAsync(client, "/api/v1/exports/tenant", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using HttpResponseMessage response = await fixture.Key.GetAsync(client, "/api/v1/exports/tenant", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);

        using MemoryStream buffer = new(await response.Content.ReadAsByteArrayAsync(Ct));
        using ZipArchive archive = new(buffer, ZipArchiveMode.Read);
        List<string> names = [.. archive.Entries.Select(static entry => entry.FullName)];
        Assert.Contains("manifest.json", names);
        Assert.Contains("tenant.ndjson", names);
        Assert.Contains("links.ndjson", names);
        Assert.Contains("installs.ndjson", names);
        Assert.Contains("attributions.ndjson", names);

        using Stream manifestStream = archive.GetEntry("manifest.json")!.Open();
        using JsonDocument manifest = await JsonDocument.ParseAsync(manifestStream, cancellationToken: Ct);
        Assert.Equal(fixture.TenantId, manifest.RootElement.GetProperty("tenant_id").GetGuid());
        JsonElement counts = manifest.RootElement.GetProperty("counts");
        Assert.Equal(2, counts.GetProperty("links.ndjson").GetInt64());
        Assert.Equal(1, counts.GetProperty("installs.ndjson").GetInt64());
        Assert.Equal(1, counts.GetProperty("attributions.ndjson").GetInt64());

        using Stream linksStream = archive.GetEntry("links.ndjson")!.Open();
        using StreamReader reader = new(linksStream);
        string links = await reader.ReadToEndAsync(Ct);
        Assert.Contains(seeded.LinkId.ToString(CultureInfo.InvariantCulture), links, StringComparison.Ordinal);
    }

    private static long SumOf(JsonElement rows, string member) =>
        rows.EnumerateArray().Sum(row => row.GetProperty(member).GetInt64());

    /// <summary>The mark of the first click of a domain.</summary>
    private Task<DateTime?> FirstClickAsync(Guid domainId) =>
        Sql.ScalarAsync<DateTime?>(Database.DataSource, "SELECT first_click_at FROM domains WHERE id = $1", [domainId], Ct);

    /// <summary>Writes the hourly rollup of one click, as an earlier pass left it.</summary>
    private Task<int> SeedRollupAsync(Fixture fixture, long linkId, DateTimeOffset bucket) =>
        Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO click_rollup_hourly (bucket, tenant_id, link_id, country, platform, channel, is_bot, clicks, updated_at)
            VALUES ($1, $2, $3, 'unknown', 'ios', 'unknown', false, 1, $1)
            """,
            [bucket.UtcDateTime, fixture.TenantId, linkId],
            Ct);

    private async Task<(Guid DomainId, long LinkId)> SeedDomainWithLinkAsync(Fixture fixture, string name)
    {
        Guid domainId = await TestSeed.DomainAsync(Database, fixture.TenantId, TestSeed.UniqueHost(name), cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, domainId, "one", "https://example.com/", cancellationToken: Ct);

        return (domainId, linkId);
    }

    /// <summary>
    /// One tenant's worth of traffic: two links, three clicks on the first (iOS, Android and a bot
    /// on iOS) three and two hours ago, one Android install attributed to the iOS click by install
    /// referrer.
    /// </summary>
    private async Task<Seeded> SeedEventsAsync(Fixture fixture)
    {
        long linkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "measured", "https://example.com/", cancellationToken: Ct);
        long otherLinkId = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "quiet", "https://example.com/quiet", cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, fixture.TenantId, fixture.DomainId, "android", "sk.example.measured", cancellationToken: Ct);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset hour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        string tag = fixture.Tag;

        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, tag + "-ios", now.AddHours(-3), osFamily: "iOS", cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, tag + "-android", now.AddHours(-2), osFamily: "Android", cancellationToken: Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, linkId, tag + "-bot", now.AddHours(-2), isBot: true, osFamily: "iOS", cancellationToken: Ct);

        Guid installRowId = await TestSeed.InstallAsync(Database, fixture.TenantId, appId, tag + "-install", cancellationToken: Ct);
        _ = await TestSeed.AttributionAsync(Database, fixture.TenantId, installRowId, tag + "-ios", linkId, cancellationToken: Ct);

        return new Seeded(linkId, otherLinkId, hour.AddHours(-6), hour.AddHours(-1));
    }

    private async Task<Fixture> SeedAsync(
        string name, Action<Dictionary<string, string?>>? configure = null, TimeProvider? clock = null)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost =
            StartControl(configure, replaceServices: clock is null ? null : services => services.AddSingleton(clock));
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);
        return new Fixture(controlHost, key, tenantId, domainId);
    }

    private sealed record Seeded(long LinkId, long OtherLinkId, DateTimeOffset AlignedFrom, DateTimeOffset AlignedTo);

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        Guid DomainId)
    {
        /// <summary>A short token unique to the tenant, so click ids never collide across tests.</summary>
        public string Tag => TenantId.ToString("N")[..8];
    }
}
