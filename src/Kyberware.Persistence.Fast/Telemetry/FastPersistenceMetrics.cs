using System.Diagnostics.Metrics;

namespace Kyberware.Persistence.Fast.Telemetry;

/// <summary>
/// The instruments this module publishes.
/// </summary>
/// <remarks>
/// <para>
/// Instrument names use the OpenTelemetry dotted spelling. A Prometheus exporter renders
/// <c>kyberware.click_events.dropped</c> as <c>kyberware_click_events_dropped_total</c>, which is the metric
/// an alert watches. That alert is the point: dropping click events is a deliberate trade
/// under load, but a silent one would mean campaign numbers quietly going wrong with nothing
/// to notice it. So the counter covers every way a running process loses an event, and its
/// <c>reason</c> tag, one of <see cref="ClickEventLossReasons"/>, says which.
/// </para>
/// <para>
/// <see cref="MeterName"/> is public so the telemetry module can add this meter to the OpenTelemetry
/// pipeline without a string literal duplicated across projects.
/// </para>
/// </remarks>
public sealed class FastPersistenceMetrics : IDisposable
{
    /// <summary>Meter name to register with the OpenTelemetry metrics provider.</summary>
    public const string MeterName = "Kyberware.Persistence.Fast";

    private readonly Meter _meter;
    private readonly Counter<long> _clickEventsDropped;
    private readonly Counter<long> _clickEventsWritten;
    private readonly Counter<long> _sdkEventsWritten;
    private readonly Counter<long> _batchWriteFailures;

    /// <summary>
    /// Last probe result for the shared cache: <c>-1</c> until the first probe (or forever, when no
    /// L2 is configured), then <c>1</c> for answering and <c>0</c> for unreachable.
    /// </summary>
    private long _distributedCacheUp = -1;

    /// <summary>Creates the instruments.</summary>
    /// <param name="meterFactory">
    /// Meter factory supplied by the host, so a test can observe the instruments through
    /// <c>MetricCollector</c>. When it is <see langword="null"/> — a host that never called
    /// <c>AddMetrics</c> — the meter is created directly, so metrics still flow to any listener.
    /// </param>
    public FastPersistenceMetrics(IMeterFactory? meterFactory)
    {
        _meter = meterFactory is null ? new Meter(MeterName) : meterFactory.Create(MeterName);

        _clickEventsDropped = _meter.CreateCounter<long>(
            "kyberware.click_events.dropped",
            unit: "{event}",
            description: "Click events lost before they were stored, by reason: channel_full, write_failed or " +
                "stopping. Any non-zero rate is an alert.");

        _clickEventsWritten = _meter.CreateCounter<long>(
            "kyberware.click_events.written",
            unit: "{event}",
            description: "Click events successfully copied into the click stream.");

        _sdkEventsWritten = _meter.CreateCounter<long>(
            "kyberware.sdk_events.written",
            unit: "{event}",
            description: "SDK reported events successfully copied into storage.");

        _batchWriteFailures = _meter.CreateCounter<long>(
            "kyberware.event_batch.failures",
            unit: "{batch}",
            description: "Batches that could not be written and were discarded.");

        _ = _meter.CreateObservableGauge(
            "kyberware.cache.l2.up",
            ObserveDistributedCacheUp,
            unit: "1",
            description: "1 while the shared (L2) cache answers, 0 while it is unreachable and resolves fall " +
                "through to L1 and PostgreSQL. Not reported when no L2 is configured.");
    }

    /// <summary>Counts click events that were lost.</summary>
    /// <param name="reason">Why, one of <see cref="ClickEventLossReasons"/>.</param>
    /// <param name="count">Number of events.</param>
    public void ClickEventsDropped(string reason, int count) =>
        _clickEventsDropped.Add(count, new KeyValuePair<string, object?>("reason", reason));

    /// <summary>Counts a batch of click events written to storage.</summary>
    /// <param name="count">Number of rows in the batch.</param>
    public void ClickEventsWritten(int count) => _clickEventsWritten.Add(count);

    /// <summary>Counts a batch of SDK events written to storage.</summary>
    /// <param name="count">Number of rows in the batch.</param>
    public void SdkEventsWritten(int count) => _sdkEventsWritten.Add(count);

    /// <summary>Records the latest answer of the shared cache probe.</summary>
    /// <param name="reachable">Whether the shared cache answered the probe.</param>
    public void DistributedCacheProbed(bool reachable) =>
        Interlocked.Exchange(ref _distributedCacheUp, reachable ? 1 : 0);

    /// <summary>Counts one batch that failed to write.</summary>
    /// <param name="kind">Which stream failed: <c>click</c> or <c>sdk</c>.</param>
    public void BatchWriteFailed(string kind) => _batchWriteFailures.Add(1, new KeyValuePair<string, object?>("stream", kind));

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();

    private IEnumerable<Measurement<long>> ObserveDistributedCacheUp()
    {
        long state = Interlocked.Read(ref _distributedCacheUp);

        if (state >= 0)
        {
            yield return new Measurement<long>(state);
        }
    }
}
