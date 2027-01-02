using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Analytics;
using Kyberware.Control.Identity;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The reports, the statistics streams and the two exports when a tenant asks for many of them, or reads an answer slowly. All
/// tenants share the memory and the database connections of a replica, so one of them must not take all.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class AnalyticsLimitsTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Funnel = "/api/v1/analytics/funnels";
    private const string Stream = "/api/v1/analytics/stream?interval_seconds=2";
    private const string Archive = "/api/v1/exports/tenant";
    private const string Csv = "/api/v1/analytics/export?report=breakdown&dimension=referrer_host";
    private const string Issuer = "https://login.example.test/";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <summary>For a test in which a client reads nothing for some time. On a busy computer, this can be longer than an export waits.</summary>
    private static readonly TimeProvider SlowClock = new ScaledClock(0.05);

    private static readonly SymmetricSecurityKey SigningKey = new(RandomNumberGenerator.GetBytes(32));

    [RequiresDockerFact]
    public async Task TheReportsOfOneTenant_NeverTakeAllPlaces_AndTheRestWaitsOrIsRefused()
    {
        SlowStore store = new();
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services.AddSingleton<IClickAnalyticsStore>(store));
        using HttpClient client = host.CreateDirectClient();
        ControlCredentials busy = await KeyOfNewTenantAsync(host, "limits-busy");
        ControlCredentials other = await KeyOfNewTenantAsync(host, "limits-other");
        const int Accepted = AnalyticsGate.ReportsPerTenant + AnalyticsGate.WaitingReportsPerTenant;

        // The key is in memory after this request, so the next ones need no check.
        store.Open();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, busy, Funnel));
        store.Close();
        Task<HttpResponseMessage>[] requests = [.. Enumerable.Range(0, Accepted + 3).Select(_ => busy.GetAsync(client, Funnel, Ct))];

        // Three are refused at once. All others wait, and only four of them have a query.
        await Eventually.TrueAsync(
            () => Task.FromResult(requests.Count(request => request.IsCompleted) == 3 && store.RunningOf(busy.TenantId) == 4),
            "four queries and three refusals", Ct);

        foreach (Task<HttpResponseMessage> refused in requests.Where(request => request.IsCompleted).ToArray())
        {
            await AssertRefusedAsync(await refused, seconds: 5);
        }

        Task<HttpResponseMessage> ofOther = other.GetAsync(client, Funnel, Ct);
        await Eventually.TrueAsync(() => Task.FromResult(store.RunningOf(other.TenantId) == 1), "the query of the other tenant", Ct);

        store.Open();
        using HttpResponseMessage answer = await ofOther.WaitAsync(Patience, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        HttpResponseMessage[] answers = await Task.WhenAll(requests).WaitAsync(Patience, Ct);
        Assert.Equal(Accepted, answers.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(AnalyticsGate.ReportsPerTenant, store.MostOf(busy.TenantId));
        Array.ForEach(answers, response => response.Dispose());
    }

    [RequiresDockerFact]
    public async Task EachReport_TakesAPlace()
    {
        SlowStore store = new();
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services.AddSingleton<IClickAnalyticsStore>(store));
        using HttpClient client = host.CreateDirectClient();

        foreach ((string report, int most) in new[]
        {
            ("funnels", AnalyticsGate.ReportsPerTenant),
            ("timeseries", AnalyticsGate.ReportsPerTenant),
            ("breakdown?dimension=country", AnalyticsGate.ReportsPerTenant),
            ("attribution-quality", AnalyticsGate.ReportsPerTenant),
            ("export", AnalyticsGate.ExportsPerTenant),
            ("stream", AnalyticsGate.PollsPerTenant),
        })
        {
            ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-" + report.Split('?')[0]);
            store.Close();
            using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            Task<HttpResponseMessage>[] requests = [.. Enumerable.Range(0, 8).Select(_ => key.OpenAsync(client, "/api/v1/analytics/" + report, end.Token))];

            await Eventually.TrueAsync(() => Task.FromResult(store.RunningOf(key.TenantId) == most), $"{most} queries of {report}", Ct);
            await Task.Delay(200, Ct);
            Assert.Equal(most, store.MostOf(key.TenantId));
            store.Open();
            Task all = Task.WhenAll(requests);
            await all.WaitAsync(Patience, Ct);

            foreach (Task<HttpResponseMessage> request in requests)
            {
                (await request).Dispose();
            }

            await end.CancelAsync();
        }
    }

    /// <summary>The rows of a report stay in memory until its client has the answer.</summary>
    [RequiresDockerFact]
    public async Task AReportThatNobodyReads_CountsForItsTenant_AndNotForTheOthers()
    {
        const string Large = "/api/v1/analytics/breakdown?dimension=referrer_host&limit=5000";
        SlowStore store = new(rows: 100_000);
        store.Open();
        KyberwareTestHost<KyberwareControlOptions> host = StartOnKestrel(TimeProvider.System, store);
        using HttpClient client = new() { BaseAddress = host.ClientOptions.BaseAddress };
        ControlCredentials other = await KeyOfNewTenantAsync(host, "limits-unread-other");
        List<ControlCredentials> keys = [];
        List<HttpResponseMessage> unread = [];

        // As many unread answers as a replica has places.
        for (int i = 0; i < AnalyticsGate.ReportsPerReplica / AnalyticsGate.ReportsPerTenant; i++)
        {
            keys.Add(await KeyOfNewTenantAsync(host, $"limits-unread-{i}"));

            for (int report = 0; report < AnalyticsGate.ReportsPerTenant; report++)
            {
                unread.Add(await keys[i].OpenAsync(client, Large, Ct));
                Assert.Equal(HttpStatusCode.OK, unread[^1].StatusCode);
            }
        }

        Task<HttpResponseMessage> next = keys[0].GetAsync(client, Funnel, Ct);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, other, Funnel));
        await Task.Delay(500, Ct);
        Assert.False(next.IsCompleted);

        _ = await unread[0].Content.ReadAsByteArrayAsync(Ct);
        using HttpResponseMessage answer = await next.WaitAsync(Patience, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        unread.ForEach(response => response.Dispose());
    }

    [RequiresDockerFact]
    public async Task TheStreamsOfATenant_LeavePlacesForItsReports()
    {
        SlowStore store = new();
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services.AddSingleton<IClickAnalyticsStore>(store));
        using HttpClient client = host.CreateDirectClient();
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-streams");
        Task<HttpResponseMessage>[] streams =
            [.. Enumerable.Range(0, StreamAnalytics.MaxConcurrentStreamsPerTenant).Select(_ => key.OpenAsync(client, Stream, Ct))];
        await Eventually.TrueAsync(() => Task.FromResult(store.RunningOf(key.TenantId) == AnalyticsGate.PollsPerTenant), "the first polls", Ct);

        Task<HttpResponseMessage> report = key.GetAsync(client, Funnel, Ct);
        await Eventually.TrueAsync(() => Task.FromResult(store.RunningOf(key.TenantId) == AnalyticsGate.PollsPerTenant + 1), "the report", Ct);
        store.Open();
        using HttpResponseMessage answer = await report.WaitAsync(Patience, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        // Each stream gets its turn. A poll that waits does not end its stream.
        foreach (Task<HttpResponseMessage> opened in streams)
        {
            using HttpResponseMessage stream = await opened.WaitAsync(Patience, Ct);
            using StreamReader reader = new(await stream.Content.ReadAsStreamAsync(Ct));
            Assert.Equal("event: snapshot", await reader.ReadLineAsync(Ct).AsTask().WaitAsync(Patience, Ct));
        }
    }

    [RequiresDockerTheory]
    [InlineData("UPDATE api_keys SET revoked_at = now() WHERE tenant_id = $1")]
    [InlineData("UPDATE api_keys SET expires_at = now() - interval '1 second' WHERE tenant_id = $1")]
    [InlineData("UPDATE tenants SET status = 'suspended' WHERE id = $1")]
    [InlineData("UPDATE tenants SET status = 'deleted' WHERE id = $1")]
    public async Task AStream_Ends_WhenItsKeyIsNotValidAnymore(string change)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        using HttpClient client = host.CreateDirectClient();
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-revoked");
        ControlCredentials other = await KeyOfNewTenantAsync(host, "limits-valid");
        using HttpResponseMessage stream = await key.OpenAsync(client, Stream, Ct);
        using HttpResponseMessage ofOther = await other.OpenAsync(client, Stream, Ct);
        using StreamReader reader = new(await stream.Content.ReadAsStreamAsync(Ct));
        using StreamReader readerOfOther = new(await ofOther.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("event: snapshot", await reader.ReadLineAsync(Ct));

        Assert.Equal(1, await Sql.ExecuteAsync(Database.DataSource, change, [key.TenantId], Ct));

        string rest = await reader.ReadToEndAsync(Ct).WaitAsync(Patience, Ct);
        Assert.InRange(rest.Split("event:").Length - 1, 0, 1);
        await ReadUntilAsync(readerOfOther, "event: heartbeat");
        await ReadUntilAsync(readerOfOther, "event: heartbeat");
    }

    [RequiresDockerFact]
    public async Task AStreamOfAPerson_EndsWithTheToken()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            settings =>
            {
                settings["Kyberware:Identity:Oidc:Authority"] = Issuer;
                settings["Kyberware:Identity:Oidc:Audience"] = "kyberware";
            },
            replaceServices: static services => services.PostConfigure<JwtBearerOptions>(
                KyberwareAuthenticationSchemes.Oidc,
                static options =>
                {
                    options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(1);
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                        new OpenIdConnectConfiguration { Issuer = Issuer, SigningKeys = { SigningKey } });
                }));
        using HttpClient client = host.CreateDirectClient();
        Guid tenantId = await TestSeed.TenantAsync(Database, "limits-person", cancellationToken: Ct);
        using StreamReader shortOne = await OpenAsync(TimeSpan.FromSeconds(4));
        using StreamReader longOne = await OpenAsync(TimeSpan.FromMinutes(10));

        _ = await shortOne.ReadToEndAsync(Ct).WaitAsync(Patience, Ct);

        await ReadUntilAsync(longOne, "event: snapshot");
        await ReadUntilAsync(longOne, "event: heartbeat");
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE tenants SET status = 'suspended' WHERE id = $1", [tenantId], Ct);
        _ = await longOne.ReadToEndAsync(Ct).WaitAsync(Patience, Ct);

        async Task<StreamReader> OpenAsync(TimeSpan lifetime)
        {
            string token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = "kyberware",
                Expires = DateTime.UtcNow + lifetime,
                SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256),
                Claims = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["sub"] = Guid.NewGuid().ToString(),
                    ["kyberware_tenant"] = tenantId.ToString(),
                    ["kyberware_role"] = "viewer",
                },
            });
            using HttpRequestMessage request = new(HttpMethod.Get, Stream);
            request.Headers.Add("Authorization", "Bearer " + token);
            HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            return new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        }
    }

    /// <summary>
    /// The test reads nothing, so PostgreSQL cannot send all rows. When the control plane read the complete result into memory
    /// first, PostgreSQL would have nothing to send anymore.
    /// </summary>
    [RequiresDockerFact]
    public async Task TheArchive_ReadsATableRowByRow_AlsoWhenTheDatabaseIsAskedAgainAfterAnError()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            settings => settings["Kyberware:Persistence:MaxRetryCount"] = "3",
            replaceServices: services => services.AddSingleton(SlowClock));
        using HttpClient client = host.CreateDirectClient();
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-rows");
        const int Installations = 40_000;
        await SeedInstallationsAsync(key.TenantId, Installations);

        using HttpResponseMessage response = await key.OpenAsync(client, Archive, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Eventually.TrueAsync(IsSendingAsync, "PostgreSQL to wait for the reader of the archive", Ct, Patience);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.True(await IsSendingAsync(), "PostgreSQL sent all rows, but nobody read them.");

        using MemoryStream file = new();
        await response.Content.CopyToAsync(file, Ct);
        using ZipArchive archive = new(file, ZipArchiveMode.Read);
        using StreamReader manifest = new(archive.GetEntry("manifest.json")!.Open());
        using JsonDocument counts = JsonDocument.Parse(await manifest.ReadToEndAsync(Ct));
        Assert.Equal(Installations, counts.RootElement.GetProperty("counts").GetProperty("installs.ndjson").GetInt32());
        using StreamReader installs = new(archive.GetEntry("installs.ndjson")!.Open());
        int lines = 0;

        while (await installs.ReadLineAsync(Ct) is { } line)
        {
            using JsonDocument row = JsonDocument.Parse(line);
            Assert.Equal($"install-{lines++}", row.RootElement.GetProperty("install_id").GetString());
        }

        Assert.Equal(Installations, lines);

        async Task<bool> IsSendingAsync() => await Sql.ScalarAsync<long>(
            Database.DataSource,
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND state = 'active' AND wait_event = 'ClientWrite' AND query LIKE '%installs%'
            """,
            cancellationToken: Ct) == 1;
    }

    [RequiresDockerFact]
    public async Task ATenant_HasOneArchiveAtATime_UntilTheClientHasIt()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services.AddSingleton(SlowClock));
        using HttpClient client = host.CreateDirectClient();
        List<ControlCredentials> keys = [];

        for (int i = 0; i < AnalyticsGate.ArchivesPerReplica; i++)
        {
            keys.Add(await KeyOfNewTenantAsync(host, $"limits-archive-{i}"));
            await SeedInstallationsAsync(keys[i].TenantId, 5_000);
        }

        ControlCredentials key = keys[0];
        ControlCredentials late = await KeyOfNewTenantAsync(host, "limits-archive-late");
        using HttpResponseMessage first = await key.OpenAsync(client, Archive, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertRefusedAsync(await key.GetAsync(client, Archive, Ct), seconds: 30);

        // The archives of other tenants need places too. When all are in use, the next tenant waits for one.
        List<HttpResponseMessage> others = [];

        foreach (ControlCredentials other in keys.Skip(1))
        {
            others.Add(await other.OpenAsync(client, Archive, Ct));
            Assert.Equal(HttpStatusCode.OK, others[^1].StatusCode);
        }

        Task<HttpResponseMessage>[] ofLate = [late.OpenAsync(client, Archive, Ct), late.OpenAsync(client, Archive, Ct)];
        Task<HttpResponseMessage> refused = await Task.WhenAny(ofLate).WaitAsync(Patience, Ct);
        await AssertRefusedAsync(await refused, seconds: 30);
        Task<HttpResponseMessage> waiting = ofLate.Single(request => request != refused);
        Assert.False(waiting.IsCompleted);

        // The place is free when the client has the last byte, and also when it goes away.
        _ = await first.Content.ReadAsByteArrayAsync(Ct);
        using HttpResponseMessage answer = await waiting.WaitAsync(Patience, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        others.ForEach(response => response.Dispose());
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, key, Archive));
    }

    [RequiresDockerFact]
    public async Task ATenant_HasOneAnalyticsExportAtATime_UntilTheClientHasIt()
    {
        SlowStore store = new(rows: 100_000);
        store.Open();
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services.AddSingleton<IClickAnalyticsStore>(store).AddSingleton(SlowClock));
        using HttpClient client = host.CreateDirectClient();
        ControlCredentials[] keys =
            [await KeyOfNewTenantAsync(host, "limits-csv-1"), await KeyOfNewTenantAsync(host, "limits-csv-2"), await KeyOfNewTenantAsync(host, "limits-csv-3")];

        foreach (string format in new[] { "csv", "parquet" })
        {
            string path = $"{Csv}&format={format}";
            using HttpResponseMessage first = await keys[0].OpenAsync(client, path, Ct);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            await AssertRefusedAsync(await keys[0].GetAsync(client, path, Ct), seconds: 30);
            using HttpResponseMessage second = await keys[1].OpenAsync(client, path, Ct);
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            Task<HttpResponseMessage> waiting = keys[2].GetAsync(client, path, Ct);

            // A report on the screen is not an export.
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, keys[0], Funnel));
            Assert.False(waiting.IsCompleted);
            _ = await first.Content.ReadAsByteArrayAsync(Ct);
            using HttpResponseMessage third = await waiting.WaitAsync(Patience, Ct);
            Assert.Equal(HttpStatusCode.OK, third.StatusCode);
            _ = await second.Content.ReadAsByteArrayAsync(Ct);
        }
    }

    /// <summary>The real server, because only its connection shows what a client gets that is too slow.</summary>
    [RequiresDockerTheory]
    [InlineData(Archive, 30)]
    [InlineData(Csv, 15)]
    [InlineData(Csv + "&format=parquet", 15)]
    public async Task AnExportThatTakesTooLong_Ends_AndItsPlaceIsFree(string path, int minutes)
    {
        AlarmClock clock = new(TimeSpan.FromMinutes(minutes));
        SlowStore store = new(rows: 100_000);
        store.Open();
        KyberwareTestHost<KyberwareControlOptions> host = StartOnKestrel(clock, store);
        using HttpClient client = new() { BaseAddress = host.ClientOptions.BaseAddress };
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-long");
        await SeedInstallationsAsync(key.TenantId, 40_000);
        using HttpResponseMessage slow = await key.OpenAsync(client, path, Ct);
        Assert.Equal(HttpStatusCode.OK, slow.StatusCode);
        await AssertRefusedAsync(await key.GetAsync(client, path, Ct), seconds: 30);

        clock.Ring();

        // The client does not take a part of the file for the complete one.
        _ = await Assert.ThrowsAnyAsync<HttpRequestException>(() => slow.Content.ReadAsByteArrayAsync(Ct).WaitAsync(Patience, Ct));
        await Eventually.TrueAsync(async () => await StatusAsync(client, key, path) == HttpStatusCode.OK, "a free place", Ct, Patience);
        Assert.Equal(0L, await QueriesThatWaitForAReaderAsync());
    }

    /// <summary>One second of the test is twenty seconds for the control plane.</summary>
    [RequiresDockerTheory]
    [InlineData(Archive, AnalyticsGate.ArchivesPerReplica)]
    [InlineData(Csv, AnalyticsGate.ExportsPerReplica)]
    [InlineData(Csv + "&format=parquet", AnalyticsGate.ExportsPerReplica)]
    public async Task ClientsThatAreTooSlow_LoseTheirPlaces_AndOtherTenantsGetThem(string path, int places)
    {
        SlowStore store = new(rows: 100_000);
        store.Open();
        KyberwareTestHost<KyberwareControlOptions> host = StartOnKestrel(new ScaledClock(20), store);
        using HttpClient client = new() { BaseAddress = host.ClientOptions.BaseAddress };
        ControlCredentials late = await KeyOfNewTenantAsync(host, "limits-slow-late");
        List<ControlCredentials> keys = [];
        List<HttpResponseMessage> answers = [];

        for (int i = 0; i < places; i++)
        {
            keys.Add(await KeyOfNewTenantAsync(host, $"limits-slow-{i}"));
            await SeedInstallationsAsync(keys[i].TenantId, 20_000);
        }

        foreach (ControlCredentials key in keys)
        {
            answers.Add(await key.OpenAsync(client, path, Ct));
            Assert.Equal(HttpStatusCode.OK, answers[^1].StatusCode);
        }

        // One client reads, but slowly. The others read nothing.
        Task slow = ReadSlowlyAsync(answers[0], bytes: 4096, pause: TimeSpan.FromMilliseconds(50));
        // This is less than the longest time of an export.
        await Eventually.TrueAsync(async () => await StatusAsync(client, late, path) == HttpStatusCode.OK, "a place", Ct, TimeSpan.FromSeconds(30));
        _ = await Assert.ThrowsAnyAsync<IOException>(() => slow.WaitAsync(Patience, Ct));

        // A tenant can start its next export only when the one before has ended.
        foreach (ControlCredentials key in keys)
        {
            await Eventually.TrueAsync(async () => await StatusAsync(client, key, path) == HttpStatusCode.OK, "the end of each export", Ct, Patience);
        }

        foreach (HttpResponseMessage answer in answers.Skip(1))
        {
            _ = await Assert.ThrowsAnyAsync<HttpRequestException>(() => answer.Content.ReadAsByteArrayAsync(Ct).WaitAsync(Patience, Ct));
        }

        await Eventually.TrueAsync(async () => await QueriesThatWaitForAReaderAsync() == 0, "the end of the queries", Ct);
        answers.ForEach(answer => answer.Dispose());
    }

    /// <summary>The same clock as in the test before. The client needs minutes, but it is fast enough.</summary>
    [RequiresDockerFact]
    public async Task AClientThatIsFastEnough_GetsTheCompleteArchive()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartOnKestrel(new ScaledClock(20), new SlowStore());
        using HttpClient client = new() { BaseAddress = host.ClientOptions.BaseAddress };
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-steady");
        await SeedInstallationsAsync(key.TenantId, 40_000);
        long start = Stopwatch.GetTimestamp();

        using HttpResponseMessage response = await key.OpenAsync(client, Archive, Ct);
        using MemoryStream file = await ReadSlowlyAsync(response, bytes: 128 * 1024, pause: TimeSpan.FromMilliseconds(20));

        Assert.True(Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(2), "The client was too fast for this test.");
        using ZipArchive archive = new(file, ZipArchiveMode.Read);
        Assert.NotNull(archive.GetEntry("manifest.json"));
    }

    [RequiresDockerFact]
    public async Task AnArchive_Ends_BeforeTheNextTable_WhenItsKeyIsNotValidAnymore()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services.AddSingleton(SlowClock));
        using HttpClient client = host.CreateDirectClient();
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-revoked-table");
        await SeedInstallationsAsync(key.TenantId, 40_000);
        using HttpResponseMessage response = await key.OpenAsync(client, Archive, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Eventually.TrueAsync(async () => await QueriesThatWaitForAReaderAsync() == 1, "the table of the installations", Ct, Patience);

        await RevokeAsync(key);

        _ = await Assert.ThrowsAnyAsync<HttpRequestException>(() => response.Content.ReadAsByteArrayAsync(Ct).WaitAsync(Patience, Ct));
        await AssertThePlaceIsFreeAsync(host, client, key.TenantId, Archive);
    }

    /// <summary>The alarm is the regular check. The client reads nothing, so the export never comes to its next table.</summary>
    [RequiresDockerTheory]
    [InlineData(Archive)]
    [InlineData(Csv)]
    [InlineData(Csv + "&format=parquet")]
    public async Task AnExport_Ends_WhileItWrites_WhenItsKeyIsNotValidAnymore(string path)
    {
        AlarmClock clock = new(ExportAnswer.CheckInterval);
        SlowStore store = new(rows: 100_000);
        store.Open();
        KyberwareTestHost<KyberwareControlOptions> host = StartOnKestrel(clock, store);
        using HttpClient client = new() { BaseAddress = host.ClientOptions.BaseAddress };
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-revoked-write");
        await SeedInstallationsAsync(key.TenantId, 40_000);
        using HttpResponseMessage response = await key.OpenAsync(client, path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // A check of a valid key changes nothing.
        clock.Ring();
        await Task.Delay(500, Ct);
        await AssertRefusedAsync(await key.GetAsync(client, path, Ct), seconds: 30);

        await RevokeAsync(key);
        clock.Ring();

        await AssertThePlaceIsFreeAsync(host, client, key.TenantId, path);
        _ = await Assert.ThrowsAnyAsync<HttpRequestException>(() => response.Content.ReadAsByteArrayAsync(Ct).WaitAsync(Patience, Ct));
    }

    [RequiresDockerFact]
    public async Task AStatisticsExport_WritesNothing_WhenItsKeyIsNotValidAnymoreAfterTheQuery()
    {
        SlowStore store = new();
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services.AddSingleton<IClickAnalyticsStore>(store));
        using HttpClient client = host.CreateDirectClient();
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-revoked-query");
        Task<HttpResponseMessage> export = key.GetAsync(client, Csv, Ct);
        await Eventually.TrueAsync(() => Task.FromResult(store.RunningOf(key.TenantId) == 1), "the query", Ct);

        await RevokeAsync(key);
        store.Open();

        _ = await Assert.ThrowsAnyAsync<Exception>(() => export.WaitAsync(Patience, Ct));
        await AssertThePlaceIsFreeAsync(host, client, key.TenantId, Csv);
    }

    /// <summary>In HTTP/1.0, which some proxies speak, the end of the connection is the end of a file. Only a broken one says more.</summary>
    [RequiresDockerFact]
    public async Task AnArchiveWhoseQueryFails_IsNotACompleteFile_AlsoInHttp10()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartOnKestrel(SlowClock, new SlowStore());
        using HttpClient client = new(new OldClient()) { BaseAddress = host.ClientOptions.BaseAddress };
        ControlCredentials key = await KeyOfNewTenantAsync(host, "limits-failed");
        await SeedInstallationsAsync(key.TenantId, 40_000);
        using HttpResponseMessage response = await key.OpenAsync(client, Archive, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.TransferEncodingChunked);
        await Eventually.TrueAsync(async () => await QueriesThatWaitForAReaderAsync() == 1, "the table of the installations", Ct, Patience);

        Assert.True(await Sql.ScalarAsync<bool>(
            Database.DataSource,
            "SELECT bool_and(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'ClientWrite'",
            cancellationToken: Ct));

        _ = await Assert.ThrowsAnyAsync<HttpRequestException>(() => response.Content.ReadAsByteArrayAsync(Ct).WaitAsync(Patience, Ct));
        await Eventually.TrueAsync(async () => await StatusAsync(client, key, Archive) == HttpStatusCode.OK, "a free place", Ct, Patience);
    }

    /// <summary>The real server, because only its connection shows how fast a client reads.</summary>
    private KyberwareTestHost<KyberwareControlOptions> StartOnKestrel(TimeProvider clock, IClickAnalyticsStore store)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(replaceServices: services => services
            .AddSingleton(clock)
            .AddSingleton(store));
        host.UseKestrel(0);
        host.StartServer();

        return host;
    }

    private static async Task<MemoryStream> ReadSlowlyAsync(HttpResponseMessage response, int bytes, TimeSpan pause)
    {
        await using Stream body = await response.Content.ReadAsStreamAsync(Ct);
        MemoryStream file = new();
        byte[] buffer = new byte[bytes];

        while (await body.ReadAtLeastAsync(buffer, bytes, throwOnEndOfStream: false, Ct) is > 0 and int read)
        {
            file.Write(buffer, 0, read);
            await Task.Delay(pause, Ct);
        }

        file.Position = 0;

        return file;
    }

    private async Task<long> QueriesThatWaitForAReaderAsync() => await Sql.ScalarAsync<long>(
        Database.DataSource,
        "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'ClientWrite'",
        cancellationToken: Ct);

    private async Task RevokeAsync(ControlCredentials key) =>
        Assert.Equal(1, await Sql.ExecuteAsync(Database.DataSource, "UPDATE api_keys SET revoked_at = now() WHERE tenant_id = $1", [key.TenantId], Ct));

    private async Task AssertThePlaceIsFreeAsync(
        KyberwareTestHost<KyberwareControlOptions> host,
        HttpClient client,
        Guid tenantId,
        string path)
    {
        ControlCredentials valid = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        await Eventually.TrueAsync(async () => await StatusAsync(client, valid, path) == HttpStatusCode.OK, "a free place", Ct, Patience);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, int seconds)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(seconds), response.Headers.RetryAfter?.Delta);
            using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(ProblemCodes.RateLimited, problem.RootElement.GetProperty("type").GetString());
        }
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, ControlCredentials key, string path)
    {
        using HttpResponseMessage response = await key.GetAsync(client, path, Ct);

        return response.StatusCode;
    }

    private static async Task ReadUntilAsync(StreamReader reader, string line)
    {
        while (await reader.ReadLineAsync(Ct).AsTask().WaitAsync(Patience, Ct) is { } read)
        {
            if (read == line)
            {
                return;
            }
        }

        Assert.Fail($"The stream ended before \"{line}\".");
    }

    private async Task<ControlCredentials> KeyOfNewTenantAsync(KyberwareTestHost<KyberwareControlOptions> host, string slug)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, slug, "full", Ct);

        return await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
    }

    /// <summary>Installations with a text that no compression makes much smaller, so that their file is larger than each buffer.</summary>
    private async Task SeedInstallationsAsync(Guid tenantId, int count)
    {
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId: null, "android", "sk.example.shop", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO installs (tenant_id, app_id, install_id, first_open_at, raw_referrer, platform, created_at)
            SELECT $1, $2, 'install-' || n, now(),
                   (SELECT string_agg(md5(n::text || part::text || $1::text), '') FROM generate_series(1, 30) AS part),
                   'android', '2026-01-01T00:00:00Z'::timestamptz + n * interval '1 second'
            FROM generate_series(0, $3 - 1) AS n
            """,
            [tenantId, appId, count],
            Ct);
    }

    /// <summary>A clock whose timer for one length ends only when the test says so. The other timers are slow.</summary>
    private sealed class AlarmClock(TimeSpan length) : ScaledClock(0.05)
    {
        private readonly ConcurrentStack<Action> _alarms = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != length)
            {
                return base.CreateTimer(callback, state, dueTime, period);
            }

            _alarms.Push(() => callback(state));

            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        /// <summary>Lets the time of the last timer end. A service of the host can have an older one with the same length.</summary>
        public void Ring()
        {
            Assert.True(_alarms.TryPeek(out Action? alarm));
            alarm();
        }
    }

    /// <summary>A clock that runs faster or slower than the real one. The time of day is the real one.</summary>
    private class ScaledClock(double factor) : TimeProvider
    {
        public override long TimestampFrequency => (long)(base.TimestampFrequency / factor);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new ScaledTimer(base.CreateTimer(callback, state, Scale(dueTime), Scale(period)), Scale);

        private TimeSpan Scale(TimeSpan time) => time == Timeout.InfiniteTimeSpan ? time : time / factor;

        private sealed class ScaledTimer(ITimer timer, Func<TimeSpan, TimeSpan> scale) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(scale(dueTime), scale(period));

            public void Dispose() => timer.Dispose();

            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }

    /// <summary>Sends each request in HTTP/1.0.</summary>
    private sealed class OldClient() : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Version = HttpVersion.Version10;

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A store whose queries last as long as the test wants.</summary>
    private sealed class SlowStore(int rows = 1) : IClickAnalyticsStore
    {
        private readonly ConcurrentDictionary<Guid, (int Running, int Most)> _queries = new();
        private volatile TaskCompletionSource _isOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _isOpen.TrySetResult();

        public void Close() => _isOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public int RunningOf(Guid tenantId) => _queries.GetValueOrDefault(tenantId).Running;

        public int MostOf(Guid tenantId) => _queries.GetValueOrDefault(tenantId).Most;

        public Task<IReadOnlyList<TimeSeriesPoint>> GetTimeSeriesAsync(AnalyticsQuery query, CancellationToken ct) =>
            AnswerAsync<IReadOnlyList<TimeSeriesPoint>>(query, [], ct);

        public Task<IReadOnlyList<BreakdownRow>> GetBreakdownAsync(AnalyticsQuery query, string dimension, CancellationToken ct) =>
            AnswerAsync<IReadOnlyList<BreakdownRow>>(
                query,
                [.. Enumerable.Range(0, rows).Select(i => new BreakdownRow($"{Guid.NewGuid():N}{Guid.NewGuid():N}{Guid.NewGuid():N}.example", rows - i, 0) { Values = [] })],
                ct);

        public Task<FunnelSummary> GetFunnelAsync(AnalyticsQuery query, CancellationToken ct) =>
            AnswerAsync(query, new FunnelSummary(1, 0, 0, 0, 0m), ct);

        public Task<IReadOnlyList<MatchTypeSummary>> GetMatchTypesAsync(AnalyticsQuery query, CancellationToken ct) =>
            AnswerAsync<IReadOnlyList<MatchTypeSummary>>(query, [], ct);

        private async Task<T> AnswerAsync<T>(AnalyticsQuery query, T answer, CancellationToken ct)
        {
            _ = _queries.AddOrUpdate(query.TenantId, (1, 1), static (_, now) => (now.Running + 1, Math.Max(now.Most, now.Running + 1)));

            try
            {
                await _isOpen.Task.WaitAsync(ct);

                return answer;
            }
            finally
            {
                _ = _queries.AddOrUpdate(query.TenantId, (0, 0), static (_, now) => (now.Running - 1, now.Most));
            }
        }
    }
}
