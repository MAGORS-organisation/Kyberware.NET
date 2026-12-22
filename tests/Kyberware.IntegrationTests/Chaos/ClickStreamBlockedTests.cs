using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Net;

using Kyberware.Edge.Configuration;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Npgsql;

namespace Kyberware.IntegrationTests.Chaos;

/// <summary>
/// With the click stream unable to take rows, the edge serves every redirect, accounts for every
/// click, and does not bury its log.
/// </summary>
/// <remarks>
/// A lock on <c>click_events</c> makes the outage: links still resolve, and every write to the stream
/// waits until it times out. The channel is tiny, so the forty clicks of the test stand for the hundred
/// thousand it takes in production. Which click is lost for which reason depends on timing. That none
/// is lost silently does not.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The hosts started here are handed to KyberwareIntegrationTest.DisposeWithTest, which "
                    + "disposes them at the end of the test.")]
public sealed class ClickStreamBlockedTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const int Clicks = 40;

    [RequiresDockerFact]
    public async Task WhileTheStreamIsBlocked_EveryRedirectIsServed_AndEveryClickIsStoredOrCounted()
    {
        string host = TestSeed.UniqueHost("blocked-stream");
        Guid tenantId = await TestSeed.TenantAsync(Database, "blocked-stream", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "busy", "https://example.test/busy", cancellationToken: Ct);

        WarningLog log = new();
        WebApplicationFactory<EdgeOptions> edge = StartEdge(settings =>
            {
                settings["Kyberware:Persistence:Fast:ClickEventChannelCapacity"] = "2";
                settings["Kyberware:Persistence:Fast:ClickEventBatchSize"] = "1";
                settings["Kyberware:Persistence:Fast:ClickEventFlushMilliseconds"] = "1";

                // Also the time one batch may take before it counts as failed.
                settings["Kyberware:Persistence:Fast:ShutdownFlushSeconds"] = "1";
            })
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(
                services => services.AddSingleton<ILoggerProvider>(log)));
        DisposeWithTest(edge);

        using HttpClient client = edge.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using LostClicks lost = new(edge.Services);

        await using (NpgsqlConnection blocker = await Database.DataSource.OpenConnectionAsync(Ct))
        await using (NpgsqlTransaction transaction = await blocker.BeginTransactionAsync(Ct))
        {
            await using (NpgsqlCommand command = new("LOCK TABLE click_events IN ACCESS EXCLUSIVE MODE", blocker, transaction))
            {
                _ = await command.ExecuteNonQueryAsync(Ct);
            }

            for (int i = 0; i < Clicks; i++)
            {
                using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/busy", UriKind.Relative));
                request.Headers.Host = host;
                using HttpResponseMessage response = await client.SendAsync(request, Ct);

                Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            }

            // Released only after a write has given up, so both ways to lose a click have happened.
            await Eventually.TrueAsync(
                () => Task.FromResult(lost.Of("write_failed") > 0),
                "a blocked batch to be given up and its event counted",
                Ct);
        }

        await Eventually.TrueAsync(
            async () => await StoredAsync(linkId) + lost.Total == Clicks,
            "every click to be stored or counted as lost",
            Ct);

        Assert.True(lost.Of("channel_full") > 0);

        // Not one line per lost click, which is what buries a log when it is needed most.
        Assert.InRange(log.AboutDroppedClicks.Count, 1, 3);
    }

    private Task<long> StoredAsync(long linkId) =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM click_events WHERE link_id = $1", [linkId], Ct);

    /// <summary>What the host counts on <c>kyberware.click_events.dropped</c>, by reason.</summary>
    private sealed class LostClicks : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentDictionary<string, long> _byReason = new(StringComparer.Ordinal);

        internal LostClicks(IServiceProvider services)
        {
            IMeterFactory factory = services.GetRequiredService<IMeterFactory>();

            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, factory)
                    && string.Equals(instrument.Name, "kyberware.click_events.dropped", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (string.Equals(tag.Key, "reason", StringComparison.Ordinal))
                    {
                        _ = _byReason.AddOrUpdate((string)tag.Value!, measurement, (_, count) => count + measurement);
                    }
                }
            });
            _listener.Start();
        }

        internal long Total => _byReason.Values.Sum();

        internal long Of(string reason) => _byReason.GetValueOrDefault(reason);

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>Keeps the warnings of the host.</summary>
    private sealed class WarningLog : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _warnings = new();

        internal IReadOnlyList<string> AboutDroppedClicks =>
            [.. _warnings.Where(line => line.Contains("dropped", StringComparison.OrdinalIgnoreCase)
                                        && line.Contains("click event", StringComparison.OrdinalIgnoreCase))];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _warnings.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
