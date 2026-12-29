using System.Diagnostics.CodeAnalysis;
using System.Net;

using Kyberware.Control.Configuration;

namespace Kyberware.IntegrationTests.Control;

/// <summary>An SDK sends its events again after an error and without an answer. None of them gets lost, and each counts once.</summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class SdkRepeatTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Install = "install-1";

    [RequiresDockerFact]
    public async Task ARepeatedBatch_StoresEachEventWithATimeOnlyOnce()
    {
        Installation installation = await InstallAsync();
        string at = Time(DateTimeOffset.UtcNow.AddMinutes(-1));

        // Three equal events. The second request has the properties in a different order, as Swift gives them after a new start.
        foreach (string properties in (string[])["""{"a": "1", "b": "2"}""", """{"b": "2", "a": "1"}"""])
        {
            string purchase = $$"""{"type": "conversion", "name": "item", "value": 1.5, "currency": "EUR", "ts": "{{at}}", "properties": {{properties}}}""";

            Assert.Equal(4, await installation.SendAsync(purchase, purchase, purchase, """{"type": "session"}"""));
        }

        // The event without a time is a new one each time.
        Assert.Equal(["conversion 3 4.5000", "session 2 "], await StoredAsync());
    }

    /// <summary>A phone sends a batch again while the first request still runs, and two pages of a website send the same events in a different order.</summary>
    [RequiresDockerFact]
    public async Task RequestsWithTheSameEventsAtTheSameTime_StoreEachEventOnce()
    {
        Installation installation = await InstallAsync();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddHours(-1);
        string[] events =
        [
            .. Enumerable.Range(0, 60).Select(i => $$"""{"type": "conversion", "name": "item-{{i}}", "value": 1, "ts": "{{Time(start.AddMilliseconds(i))}}"}"""),
        ];

        int[] accepted = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => installation.SendAsync(
            [.. events.Skip(i % 20).Take(40).OrderBy(name => (i % 2 == 0 ? 1 : -1) * Array.IndexOf(events, name))])));

        Assert.All(accepted, static count => Assert.Equal(40, count));
        Assert.Equal(["conversion 59 59.0000"], await StoredAsync());
    }

    /// <summary>
    /// The partitions have one day each. An event of a day without a partition is in the default partition, until a worker moves the
    /// events of this day into a partition of their own.
    /// </summary>
    [RequiresDockerFact]
    public async Task AnEventNearMidnight_OrOfADayWithoutAPartition_CountsOnceToo()
    {
        Installation installation = await InstallAsync();
        DateTimeOffset midnight = new(DateTime.UtcNow.Date, TimeSpan.Zero);
        string[] events =
        [
            .. new[]
            {
                midnight.AddTicks(-1), midnight.AddMilliseconds(-1), midnight, midnight.AddDays(-20).AddMilliseconds(-1), midnight.AddDays(-20),
            }.Select(static at => $$"""{"type": "conversion", "value": 1, "ts": "{{at:O}}"}"""),
        ];

        Assert.Equal(5, await installation.SendAsync(events));
        Assert.Equal(5, await installation.SendAsync(events));
        Assert.Equal(2L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events_default", cancellationToken: Ct));

        while (await Sql.ScalarAsync<int>(Database.DataSource, "SELECT kyberware_event_partitions_create()", cancellationToken: Ct) > 0)
        {
        }

        Assert.Equal(5, await installation.SendAsync(events));
        Assert.Equal(["conversion 5 5.0000"], await StoredAsync());
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events_default", cancellationToken: Ct));
    }

    /// <summary>The first request stores the open, and then the database fails. The next one must make the match.</summary>
    [RequiresDockerFact]
    public async Task ARepeatedOpen_MakesTheMatchThatTheFirstRequestDidNotMake_AndOnlyOne()
    {
        Installation installation = await InstallAsync();
        string open = $$"""{"type": "link_open", "url": "https://{{installation.Host}}/open", "ts": "{{Time(DateTimeOffset.UtcNow.AddMinutes(-1))}}"}""";

        await using (await WriteFault.RefuseInsertsAsync(Database.DataSource, "attributions", "true", Ct))
        {
            using HttpResponseMessage failed = await installation.PostAsync(open);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }

        Assert.Equal((1L, 0L, 0L), await CountAsync());
        Assert.Equal(1, await installation.SendAsync(open));
        Assert.Equal((1L, 1L, 1L), await CountAsync());
        Assert.Equal(1, await installation.SendAsync(open));
        Assert.Equal((1L, 1L, 1L), await CountAsync());

        async Task<(long Opens, long Matches, long Webhooks)> CountAsync() => (
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events WHERE link_id IS NOT NULL", cancellationToken: Ct),
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM attributions WHERE match_type = 'direct_open'", cancellationToken: Ct),
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM webhook_deliveries", cancellationToken: Ct));
    }

    /// <summary>The identifier of an event is only in its row. So the erasure leaves nothing, and the event of a later request is there again.</summary>
    [RequiresDockerFact]
    public async Task AfterAnErasure_ARepeatedEvent_IsANewOne()
    {
        Installation installation = await InstallAsync();
        string purchase = $$"""{"type": "conversion", "value": 1, "ts": "{{Time(DateTimeOffset.UtcNow.AddMinutes(-1))}}"}""";

        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(1, await installation.SendAsync(purchase));
            Assert.Equal(1, await installation.SendAsync(purchase));
            Assert.Equal(["conversion 1 1.0000"], await StoredAsync());

            using HttpResponseMessage erased = await installation.EraseAsync();
            using JsonDocument counters = JsonDocument.Parse(await erased.Content.ReadAsStringAsync(Ct));
            Assert.Equal(1, counters.RootElement.GetProperty("erased_sdk_events").GetInt32());
            Assert.Empty(await StoredAsync());
        }
    }

    private static string Time(DateTimeOffset at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>For each type, the number of the events and the sum of their values.</summary>
    private Task<IReadOnlyList<string>> StoredAsync() => Sql.StringsAsync(
        Database.DataSource,
        "SELECT concat(event_type, ' ', count(*), ' ', sum(event_value)) FROM sdk_events GROUP BY event_type ORDER BY event_type",
        cancellationToken: Ct);

    private async Task<Installation> InstallAsync()
    {
        string host = TestSeed.UniqueHost("repeat");
        Guid tenantId = await TestSeed.TenantAsync(Database, "repeat", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "open", "https://example.com/", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO webhook_subscriptions (tenant_id, url, secret_encrypted, event_types)
            VALUES ($1, 'https://hooks.example.com/', '\x00', ARRAY['attribution.created'])
            """,
            [tenantId],
            Ct);

        // Each test sends more events than an installation may send in one minute.
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            static settings => settings["Kyberware:RateLimits:EventsBurstLimit"] = "10000");

        return new Installation(
            control.CreateDirectClient(),
            host,
            await ControlCredentials.IssueSdkKeyAsync(control, Database, tenantId, appId, Ct),
            await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct));
    }

    private sealed class Installation(HttpClient client, string host, ControlCredentials sdkKey, ControlCredentials apiKey)
    {
        internal string Host { get; } = host;

        /// <summary>Sends one batch, and gives the number of the accepted events.</summary>
        internal async Task<int> SendAsync(params string[] events)
        {
            using HttpResponseMessage response = await PostAsync(events);
            string body = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, body);
            using JsonDocument counters = JsonDocument.Parse(body);

            return counters.RootElement.GetProperty("accepted").GetInt32();
        }

        internal Task<HttpResponseMessage> PostAsync(params string[] events) => sdkKey.PostRawAsync(
            client, "/v1/events", $$"""{"install_id": "{{Install}}", "platform": "ios", "events": [{{string.Join(", ", events)}}]}""", Ct);

        internal Task<HttpResponseMessage> EraseAsync() => apiKey.DeleteAsync(client, "/api/v1/privacy/installs/" + Install, Ct);
    }
}
