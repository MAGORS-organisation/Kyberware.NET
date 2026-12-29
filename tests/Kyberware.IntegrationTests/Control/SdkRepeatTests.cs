using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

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

    /// <summary>
    /// Each SDK permits 100 events, and the one for Android 32 properties for each of them. After a <c>413</c>, an SDK drops them all.
    /// </summary>
    [RequiresDockerFact]
    public async Task AFullBatchWithManyProperties_IsNotTooLarge()
    {
        Installation installation = await InstallAsync();
        string properties = string.Join(", ", Enumerable.Range(0, 32).Select(static i => $"\"property_{i:00}\": \"{new string('v', 200)}\""));
        string view = $$$"""{"type": "custom", "name": "view", "ts": "{{{Time(DateTimeOffset.UtcNow)}}}", "properties": {{{{properties}}}}}""";

        Assert.Equal(100, await installation.SendAsync([.. Enumerable.Repeat(view, EventBatchDto.MaxEventsPerBatch)]));
        Assert.Equal(["custom 100 "], await StoredAsync());
    }

    /// <summary>
    /// The events of a body of 1 MiB can need 30 MiB of memory. So a replica handles only 4 large batches at the same time, 28 more wait,
    /// and an SDK sends the others again. A normal request needs no place.
    /// </summary>
    [RequiresDockerFact]
    public async Task ManyLargeBatchesAtTheSameTime_DoNotUseUpTheMemory()
    {
        Installation installation = await InstallAsync();
        string large = LargeEvent();
        await using NpgsqlConnection connection = await Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(Ct);
        await using NpgsqlCommand hold = new("LOCK TABLE sdk_events IN SHARE MODE", connection, transaction);
        _ = await hold.ExecuteNonQueryAsync(Ct);

        List<Task<HttpResponseMessage>> running = [.. Enumerable.Range(0, 36).Select(_ => installation.PostAsync(large))];

        for (int i = 0; i < 4; i++)
        {
            Task<HttpResponseMessage> first = await Task.WhenAny(running);
            _ = running.Remove(first);
            using HttpResponseMessage refused = await first;
            using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(5), refused.Headers.RetryAfter?.Delta);
            Assert.Equal(ProblemCodes.RateLimited, problem.RootElement.GetProperty("type").GetString());
        }

        await Eventually.TrueAsync(async () => await WritersAsync() == 4, "four large batches to be written", Ct, TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, await installation.AskForTheLinkAsync());
        Assert.Equal(4, await WritersAsync());

        await transaction.CommitAsync(Ct);

        foreach (Task<HttpResponseMessage> answer in running)
        {
            using HttpResponseMessage accepted = await answer;
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        }

        // Each request gave its place back.
        Assert.Equal(1, await installation.SendAsync(large));
        Assert.Equal(["custom 1 "], await StoredAsync());

        Task<long> WritersAsync() => Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            cancellationToken: Ct);
    }

    /// <summary>
    /// Each person who has the app can send bodies that never end. One network has 4 places at most, so its bodies do not take the
    /// places of all others.
    /// </summary>
    [RequiresDockerFact]
    public async Task OneNetwork_CannotTakeAllPlaces()
    {
        Installation installation = await InstallAsync();
        string large = LargeEvent();
        byte[] body = Encoding.UTF8.GetBytes(Installation.BatchOf(large));
        Pipe[] uploads = [.. Enumerable.Range(0, 4).Select(static _ => new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1)))];
        Task<HttpResponseMessage>[] answers = [.. uploads.Select(upload => installation.PostAsync(upload.Reader, "8.8.8.7"))];

        // With this threshold, a write ends when the server took the bytes.
        foreach (Pipe upload in uploads)
        {
            _ = await upload.Writer.WriteAsync(body.AsMemory(..^1), Ct);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync("8.8.8.8"));
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync("9.9.9.9"));

        // A proxy whose forwarded headers nobody trusts, or a server that relays the events, is in a private network.
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync("10.0.0.7"));

        foreach (Pipe upload in uploads)
        {
            _ = await upload.Writer.WriteAsync(body.AsMemory(^1..), Ct);
            await upload.Writer.CompleteAsync();
        }

        foreach (Task<HttpResponseMessage> answer in answers)
        {
            using HttpResponseMessage accepted = await answer;
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync("8.8.8.8"));

        async Task<HttpStatusCode> StatusAsync(string address)
        {
            using HttpResponseMessage response = await installation.PostFromAsync(address, large);

            return response.StatusCode;
        }
    }

    /// <summary>A place is there again after one minute, also when the client continues to send.</summary>
    [RequiresDockerFact]
    public async Task ALargeBodyThatDoesNotEnd_GivesItsPlaceBack()
    {
        Installation installation = await InstallAsync(new FastMinute());
        string large = LargeEvent();
        byte[] body = Encoding.UTF8.GetBytes(Installation.BatchOf(large));
        Pipe[] uploads = [.. Enumerable.Range(0, 4).Select(static _ => new Pipe(new PipeOptions(pauseWriterThreshold: 0)))];
        Task<HttpResponseMessage>[] answers = [.. uploads.Select(upload => installation.PostAsync(upload.Reader, "8.8.8.7"))];

        foreach (Pipe upload in uploads)
        {
            _ = await upload.Writer.WriteAsync(body.AsMemory(..^1), Ct);
        }

        foreach (Task<HttpResponseMessage> answer in answers)
        {
            using HttpResponseMessage refused = await answer;
            Assert.Equal(HttpStatusCode.RequestTimeout, refused.StatusCode);
        }

        using HttpResponseMessage accepted = await installation.PostFromAsync("8.8.8.7", large);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
    }

    /// <summary>A phone with a slow network can need a minute for a large batch.</summary>
    [RequiresDockerFact]
    public async Task LargeBatchesThatArriveSlowly_DoNotHoldUpTheOthers()
    {
        Installation installation = await InstallAsync();
        string large = LargeEvent();
        byte[] body = Encoding.UTF8.GetBytes(Installation.BatchOf(large));
        Pipe[] uploads = [.. Enumerable.Range(0, 8).Select(static _ => new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1)))];
        Task<HttpResponseMessage>[] answers = [.. uploads.Select(upload => installation.PostAsync(upload.Reader, "10.0.0.7"))];

        // With this threshold, a write ends when the server took the bytes.
        foreach (Pipe upload in uploads)
        {
            _ = await upload.Writer.WriteAsync(body.AsMemory(..^1), Ct);
        }

        Assert.Equal(1, await installation.SendAsync(large));

        foreach (Pipe upload in uploads)
        {
            _ = await upload.Writer.WriteAsync(body.AsMemory(^1..), Ct);
            await upload.Writer.CompleteAsync();
        }

        foreach (Task<HttpResponseMessage> answer in answers)
        {
            using HttpResponseMessage accepted = await answer;
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        }
    }

    private static string LargeEvent() =>
        $$$"""{"type": "custom", "ts": "{{{Time(DateTimeOffset.UtcNow)}}}", "properties": {"text": "{{{new string('v', 256 * 1024)}}}"}}""";

    private static string Time(DateTimeOffset at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>For each type, the number of the events and the sum of their values.</summary>
    private Task<IReadOnlyList<string>> StoredAsync() => Sql.StringsAsync(
        Database.DataSource,
        "SELECT concat(event_type, ' ', count(*), ' ', sum(event_value)) FROM sdk_events GROUP BY event_type ORDER BY event_type",
        cancellationToken: Ct);

    private async Task<Installation> InstallAsync(TimeProvider? clock = null)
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
            static settings => settings["Kyberware:RateLimits:EventsBurstLimit"] = "10000",
            replaceServices: services => services
                .AddSingleton<IStartupFilter>(new AddressOfTheRequest())
                .AddSingleton(clock ?? TimeProvider.System));

        return new Installation(
            control.CreateDirectClient(),
            host,
            await ControlCredentials.IssueSdkKeyAsync(control, Database, tenantId, appId, Ct),
            await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct));
    }

    /// <summary>A clock on which a wait of one minute ends after one second.</summary>
    private sealed class FastMinute : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime == TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(1) : dueTime, period);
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

        /// <summary>Sends one batch from an address without the limits of a network.</summary>
        internal Task<HttpResponseMessage> PostAsync(params string[] events) => PostFromAsync("10.0.0.7", events);

        internal Task<HttpResponseMessage> PostFromAsync(string address, params string[] events) =>
            PostAsync(new StringContent(BatchOf(events)), address);

        internal Task<HttpResponseMessage> PostAsync(PipeReader body, string address) => PostAsync(new StreamContent(body.AsStream()), address);

        private async Task<HttpResponseMessage> PostAsync(HttpContent body, string address)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/v1/events", UriKind.Relative)) { Content = body };
            request.Headers.Add("X-Kyberware-Sdk-Key", sdkKey.Token);
            request.Headers.Add(AddressOfTheRequest.Header, address);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            return await client.SendAsync(request, Ct);
        }

        internal static string BatchOf(params string[] events) =>
            $$"""{"install_id": "{{Install}}", "platform": "ios", "events": [{{string.Join(", ", events)}}]}""";

        internal async Task<HttpStatusCode> AskForTheLinkAsync()
        {
            using HttpResponseMessage response = await sdkKey.PostRawAsync(
                client, "/v1/resolve-link", $$"""{"url": "https://{{Host}}/open", "install_id": "{{Install}}"}""", Ct);

            return response.StatusCode;
        }

        internal Task<HttpResponseMessage> EraseAsync() => apiKey.DeleteAsync(client, "/api/v1/privacy/installs/" + Install, Ct);
    }
}
