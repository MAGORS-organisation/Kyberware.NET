using System.Diagnostics.Metrics;
using System.Globalization;

using Kyberware.Domain.Analytics;
using Kyberware.Domain.Ports;
using Kyberware.Persistence.Fast.Configuration;
using Kyberware.Persistence.Fast.Telemetry;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// What the edge reports about the click events it loses.
/// </summary>
/// <remarks>
/// Losing telemetry is a deliberate trade: a redirect never waits for the analytics layer. The trade is
/// only honest while every loss is counted on <c>kyberware_click_events_dropped_total</c>, the metric an
/// alert watches, and while the log says so without a line for every click.
/// </remarks>
public sealed class ClickEventLossTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly FastPersistenceMetrics _metrics;
    private readonly MeterListener _listener = new();
    private readonly Dictionary<string, long> _lost = new(StringComparer.Ordinal);
    private readonly CollectingLogger _log = new();
    private readonly ManualClock _clock = new();

    public ClickEventLossTests()
    {
        _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

        // The factory is the scope of the meter, so a suite that runs in parallel does not mix in here.
        IMeterFactory factory = _services.GetRequiredService<IMeterFactory>();
        _metrics = new FastPersistenceMetrics(factory);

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
            string reason = "(none)";

            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (string.Equals(tag.Key, "reason", StringComparison.Ordinal))
                {
                    reason = (string)tag.Value!;
                }
            }

            lock (_lost)
            {
                _lost[reason] = _lost.GetValueOrDefault(reason) + measurement;
            }
        });
        _listener.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _listener.Dispose();
        _metrics.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task ABatchThatCannotBeWritten_CountsEveryEventItLoses()
    {
        ChannelClickEventSink sink = Sink(capacity: 10);
        Offer(sink, 3);

        await DrainAsync(sink, new ScriptedWriter(_ => throw new TimeoutException("the database did not answer")));

        Assert.Equal(new Dictionary<string, long> { ["write_failed"] = 3 }, _lost);
    }

    [Fact]
    public async Task AFullChannel_IsCountedApartFromAFailedWrite()
    {
        ChannelClickEventSink sink = Sink(capacity: 2);
        Offer(sink, 5);

        await DrainAsync(sink, new ScriptedWriter(_ => throw new TimeoutException("the database did not answer")));

        // An operator reads the reason first: a full channel asks for a faster writer, a failed write
        // for a look at the database.
        Assert.Equal(new Dictionary<string, long> { ["channel_full"] = 3, ["write_failed"] = 2 }, _lost);
    }

    [Fact]
    public async Task AWrittenBatch_LosesNothing()
    {
        ChannelClickEventSink sink = Sink(capacity: 10);
        Offer(sink, 3);

        await DrainAsync(sink, new ScriptedWriter(_ => { }));

        Assert.Empty(_lost);
        Assert.Empty(_log.Drops);
    }

    [Fact]
    public void AnEventOfferedWhileTheHostStops_IsCounted()
    {
        ChannelClickEventSink sink = Sink(capacity: 10);
        Assert.True(sink.Complete());

        Assert.False(sink.TryWrite(Event(0)));

        Assert.Equal(1, sink.DroppedCount);
        Assert.Equal(new Dictionary<string, long> { ["stopping"] = 1 }, _lost);
    }

    [Fact]
    public async Task WhileTheChannelStaysFull_TheLogGetsOneLinePerIntervalAndTheFullTotalAtTheEnd()
    {
        ChannelClickEventSink sink = Sink(capacity: 4);
        Offer(sink, 20);

        // Thirty batches, a second apart, and in each of them more clicks than the channel has room for.
        using ClickEventBatchWriter writer = Writer(sink, new ScriptedWriter(batch =>
        {
            if (batch <= 30)
            {
                _clock.Advance(TimeSpan.FromSeconds(1));
                Offer(sink, 20);
            }
        }));
        await writer.StartAsync(Ct);

        // The writer is still running here: the empty channel ends the burst, not the shutdown.
        await _log.Reported(total: 496).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(496, sink.DroppedCount);

        // After the first batch, ten and twenty seconds later, and once the loop has caught up.
        Assert.Equal([32L, 192L, 352L, 496L], _log.Drops.Select(line => line.Total));
        Assert.Equal(496, _log.Drops.Sum(line => line.Dropped));

        await writer.StopAsync(Ct);
    }

    [Fact]
    public async Task WhatIsLostDuringShutdown_IsInTheLastLine()
    {
        ChannelClickEventSink sink = Sink(capacity: 4);
        Offer(sink, 10);

        TaskCompletionSource offered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim hostIsStopping = new();
        ScriptedWriter destination = new(batch =>
        {
            Offer(sink, 10);

            if (batch == 1)
            {
                offered.SetResult();
                Assert.True(hostIsStopping.Wait(TimeSpan.FromSeconds(30), CancellationToken.None));
            }
        });

        using ClickEventBatchWriter writer = Writer(sink, destination);
        await writer.StartAsync(Ct);
        await offered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // The channel closes while a batch is being written, and requests that are still running offer
        // ten more events to it. No time passes, so only the end of the loop can report them.
        Task stopped = writer.StopAsync(Ct);
        hostIsStopping.Set();
        await stopped;

        Assert.Equal([12L, 22L], _log.Drops.Select(line => line.Total));
    }

    private ChannelClickEventSink Sink(int capacity) => new(Options(capacity), _metrics);

    private static FastPersistenceOptions Options(int capacity) => new()
    {
        ClickEventChannelCapacity = capacity,
        ClickEventBatchSize = capacity,
        ClickEventFlushMilliseconds = 1,
    };

    /// <summary>Runs the drain loop until it wrote, or tried to write, everything the sink holds.</summary>
    private async Task DrainAsync(ChannelClickEventSink sink, ScriptedWriter destination)
    {
        using ClickEventBatchWriter writer = Writer(sink, destination);

        await writer.StartAsync(Ct);

        // Stopped before the loop starts, the service never runs it.
        await destination.FirstBatch.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await writer.StopAsync(Ct);
    }

    private ClickEventBatchWriter Writer(ChannelClickEventSink sink, ScriptedWriter destination) =>
        new(sink, destination, _metrics, Options(capacity: 10), _clock, _log);

    private static void Offer(ChannelClickEventSink sink, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = sink.TryWrite(Event(i));
        }
    }

    private static ClickEvent Event(int index) => new()
    {
        Id = Guid.CreateVersion7(DateTimeOffset.UnixEpoch),
        OccurredAt = DateTimeOffset.UnixEpoch,
        TenantId = Guid.Empty,
        LinkId = 0L,
        ClickId = string.Create(CultureInfo.InvariantCulture, $"loss-{index}"),
        Decision = DecisionNames.Web,
        ConsentMode = "aggregate_only",
        IsBot = false,
    };

    /// <summary>A destination whose answer to each batch the test decides.</summary>
    private sealed class ScriptedWriter(Action<int> onBatch) : IClickEventWriter
    {
        private readonly TaskCompletionSource _firstBatch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _batches;

        /// <summary>Completes when the loop hands over its first batch.</summary>
        internal Task FirstBatch => _firstBatch.Task;

        public Task WriteBatchAsync(IReadOnlyList<ClickEvent> batch, CancellationToken ct)
        {
            _ = _firstBatch.TrySetResult();
            onBatch(++_batches);

            return Task.CompletedTask;
        }
    }

    /// <summary>A clock that moves only when the test says so. Its timers stay those of the machine.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _elapsed;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _elapsed);

        internal void Advance(TimeSpan by) => Interlocked.Add(ref _elapsed, by.Ticks);
    }

    /// <summary>Keeps the lines about dropped events; the lines about failed batches are errors.</summary>
    private sealed class CollectingLogger : ILogger<ClickEventBatchWriter>
    {
        private readonly Lock _gate = new();
        private readonly List<(long Dropped, long Total)> _drops = [];
        private readonly List<(long Total, TaskCompletionSource Line)> _awaited = [];

        internal IReadOnlyList<(long Dropped, long Total)> Drops
        {
            get
            {
                lock (_gate)
                {
                    return [.. _drops];
                }
            }
        }

        /// <summary>Completes when a line reports the given total.</summary>
        internal Task Reported(long total)
        {
            TaskCompletionSource line = new(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_gate)
            {
                if (_drops.Exists(drop => drop.Total == total))
                {
                    line.SetResult();
                }
                else
                {
                    _awaited.Add((total, line));
                }
            }

            return line.Task;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning && state is IReadOnlyList<KeyValuePair<string, object?>> values)
            {
                Dictionary<string, object?> named = values.ToDictionary(StringComparer.Ordinal);
                long total = (long)named["Total"]!;

                lock (_gate)
                {
                    _drops.Add(((long)named["Dropped"]!, total));
                    _awaited.FindAll(awaited => awaited.Total == total).ForEach(awaited => _ = awaited.Line.TrySetResult());
                }
            }
        }
    }
}
