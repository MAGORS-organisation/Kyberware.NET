using System.Threading.Channels;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The live session of <c>kyberware watch</c> after the first numbers arrived: one thread of control that ticks every
/// <see cref="Tick"/>, starts and collects the network work (the stream connections, their pumps and the background
/// reads) and shows the result through the sink, until q, <c>--stop-after</c>, Ctrl+C or a failure that ends it.
/// </summary>
/// <remarks>
/// <para>
/// A tick: (1) collect a finished connection attempt and apply every signal of the current connection; (2) for the
/// webhooks, deliveries, abuse reports and domains, in this order, apply a finished read and start it when it is due;
/// (3) the stall check, a due reconnect (collected at once when it finished at once), the <c>--stop-after</c> deadline
/// and the expiry of a notice; (4) the panel; (5) the keys; (6) the <c>--verbose</c> lines and the client notices;
/// (7) the wait.
/// </para>
/// <para>
/// The session is resilient: a failure of the stream that <see cref="StreamErrors.Transient"/> recovers from connects
/// again after the wait of <see cref="ReconnectPolicy"/>, with a notice; a routine end connects again at once without
/// one. Only a refused credential or permission, a missing route, a refused request, a redirect or a sign-in that
/// cannot be renewed end it. At the end, in this order, the session's token is cancelled, the sink stops (the panel
/// gives the terminal back first), the current connection is closed, the outstanding work is awaited, waiting keys are
/// dropped and the held <c>--verbose</c> lines are written.
/// </para>
/// </remarks>
internal sealed class WatchSession
{
    /// <summary>The wait between two ticks.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    /// <summary>How often the deliveries are read.</summary>
    public static readonly TimeSpan DeliveriesPeriod = TimeSpan.FromSeconds(30);

    /// <summary>How often the new abuse reports are read.</summary>
    public static readonly TimeSpan AbuseReportsPeriod = TimeSpan.FromSeconds(60);

    /// <summary>How often the webhooks are read.</summary>
    public static readonly TimeSpan WebhooksPeriod = TimeSpan.FromMinutes(5);

    /// <summary>How often the domains are read.</summary>
    public static readonly TimeSpan DomainsPeriod = TimeSpan.FromMinutes(5);

    /// <summary>How often the panel is drawn whole, which heals stray output.</summary>
    public static readonly TimeSpan RepaintPeriod = TimeSpan.FromSeconds(30);

    /// <summary>How long the panel shows a client notice, such as an announced wait.</summary>
    public static readonly TimeSpan ClientNoticeLifetime = TimeSpan.FromSeconds(10);

    /// <summary>The most waiting keys dropped when the panel closes.</summary>
    private const int MaxDroppedKeys = 1000;

    /// <summary>The settings of the session.</summary>
    private readonly WatchSettings _settings;

    /// <summary>The API client, built inside the diagnostics route.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>The clock.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Waits between two ticks.</summary>
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>The key presses.</summary>
    private readonly IKeyInput _keys;

    /// <summary>The panel or the feed.</summary>
    private readonly IWatchSink _sink;

    /// <summary>The held <c>--verbose</c> lines and client notices.</summary>
    private readonly WatchLog _log;

    /// <summary>Whether the <c>--verbose</c> lines are written every tick instead of after the session.</summary>
    private readonly bool _writeVerboseEachTick;

    /// <summary>Writes a <c>--verbose</c> line.</summary>
    private readonly Action<string> _writeVerbose;

    /// <summary>What the session knows.</summary>
    private readonly WatchState _state = new();

    /// <summary>The signals of the pumps, read by the loop.</summary>
    private readonly Channel<StreamSignal> _signals =
        Channel.CreateUnbounded<StreamSignal>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>The pumps and the closing of abandoned connections, awaited at the end.</summary>
    private readonly List<Task> _background = [];

    /// <summary>The webhooks read.</summary>
    private readonly ReadSlot<IReadOnlyList<WebhookResponse>> _webhooks;

    /// <summary>The deliveries read.</summary>
    private readonly ReadSlot<IReadOnlyList<WebhookDeliveryResponse>> _deliveries;

    /// <summary>The new abuse reports read.</summary>
    private readonly ReadSlot<IReadOnlyList<AbuseReportDetailResponse>> _abuseReports;

    /// <summary>The domains read (panel only).</summary>
    private readonly ReadSlot<IReadOnlyList<DomainResponse>> _domains;

    /// <summary>The current connection, or <see langword="null"/> while there is none.</summary>
    private StreamConnection? _current;

    /// <summary>The connection attempt in progress, or <see langword="null"/>.</summary>
    private Task<OpenedStream>? _connecting;

    /// <summary>When the next connection attempt starts, or <see langword="null"/> when none is planned.</summary>
    private DateTimeOffset? _reconnectDue;

    /// <summary>The clock difference for the next connection.</summary>
    private TimeSpan _skew;

    /// <summary>The failures of the stream since the last event.</summary>
    private int _attempt;

    /// <summary>The number of the last connection.</summary>
    private int _connections;

    /// <summary>When the current connection last showed a sign of life: an event, or its opening.</summary>
    private DateTimeOffset _lastSignOfLife;

    /// <summary>When the session started, for <c>--stop-after</c>.</summary>
    private DateTimeOffset _started;

    /// <summary>Creates the session.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="api">The API client.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="delay">Waits between two ticks.</param>
    /// <param name="keys">The key presses.</param>
    /// <param name="sink">The panel or the feed.</param>
    /// <param name="log">The log the API clients write to through the diagnostics route.</param>
    /// <param name="writeVerboseEachTick">
    /// Whether the <c>--verbose</c> lines are written every tick (the feed, or the panel with standard error
    /// redirected) instead of after the session.
    /// </param>
    /// <param name="writeVerbose">Writes a <c>--verbose</c> line; never routed.</param>
    public WatchSession(
        WatchSettings settings,
        KyberwareApiClient api,
        TimeProvider clock,
        Func<TimeSpan, CancellationToken, Task> delay,
        IKeyInput keys,
        IWatchSink sink,
        WatchLog log,
        bool writeVerboseEachTick,
        Action<string> writeVerbose)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(delay);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(writeVerbose);

        _settings = settings;
        _api = api;
        _clock = clock;
        _delay = delay;
        _keys = keys;
        _sink = sink;
        _log = log;
        _writeVerboseEachTick = writeVerboseEachTick;
        _writeVerbose = writeVerbose;

        _webhooks = new(WebhooksPeriod, token => WatchReads.WebhooksAsync(_api, token), _state.ApplyWebhooks);
        _deliveries = new(DeliveriesPeriod, token => WatchReads.DeliveriesAsync(_api, token), ApplyDeliveries);
        _abuseReports = new(AbuseReportsPeriod, token => WatchReads.NewAbuseReportsAsync(_api, token), _state.ApplyAbuseReports);
        _domains = new(DomainsPeriod, token => WatchReads.DomainsAsync(_api, token), _state.ApplyDomains);
    }

    /// <summary>Runs the session.</summary>
    /// <param name="first">The first connection, which the session now owns.</param>
    /// <param name="firstSnapshot">The first snapshot, already read from it.</param>
    /// <param name="firstAt">When the first snapshot arrived.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C or SIGTERM.</param>
    /// <returns>How the session ended without a failure.</returns>
    /// <exception cref="OperationCanceledException">Ctrl+C or SIGTERM.</exception>
    /// <exception cref="CliException">A failure that ends the session, already worded.</exception>
    /// <exception cref="KyberwareApiException">A failure that ends the session, for the translator.</exception>
    public async Task<WatchEnd> RunAsync(
        OpenedStream first,
        StreamEvent firstSnapshot,
        DateTimeOffset firstAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(first);

        using CancellationTokenSource session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = session.Token;
        _current = first.Connection;
        _skew = first.Skew;
        _connections = first.Connection.Number;
        _lastSignOfLife = firstAt;
        _started = _clock.GetUtcNow();

        _log.Hold();
        try
        {
            _sink.Start();
            DateTimeOffset now = _clock.GetUtcNow();
            await StepReadsAsync(now, token);
            ApplyEvent(firstSnapshot, firstAt);
            StartPump(first.Connection, eventsSeen: 1);
            FlushLog(now);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                now = _clock.GetUtcNow();

                await CollectConnectionAsync(now);
                DrainSignals(now);
                await StepReadsAsync(now, token);
                if (StepTimers(now, token) is WatchEnd stopped)
                {
                    return stopped;
                }

                // A reconnect that finished at once is handled in the tick that started it, so the wait after its
                // failure counts from the moment it failed.
                await CollectConnectionAsync(now);
                _sink.Refresh(_state, _settings, now);
                if (ReadKeys(now) is WatchEnd quit)
                {
                    return quit;
                }

                FlushLog(now);
                await _delay(Tick, token);
            }
        }
        finally
        {
            await EndAsync(session);
        }
    }

    /// <summary>Applies a stream event: the state, and the record of a snapshot or a heartbeat.</summary>
    /// <param name="streamEvent">The event.</param>
    /// <param name="at">When it arrived.</param>
    private void ApplyEvent(StreamEvent streamEvent, DateTimeOffset at)
    {
        if (streamEvent.Kind == StreamEventKind.Other)
        {
            return;
        }

        _state.ApplyEvent(streamEvent, at);
        _sink.Record(WatchRecord.From(streamEvent, at, _state, _settings));
    }

    /// <summary>Starts reading the events of a connection on its own; the reading sends signals to the loop.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="eventsSeen">The events the connection delivered before.</param>
    private void StartPump(StreamConnection connection, int eventsSeen) => _background.Add(PumpAsync(connection, eventsSeen));

    /// <summary>
    /// Reads the events of a connection until it ends, fails or is abandoned, and sends each as a signal. The signals
    /// of an abandoned connection are dropped by the loop; once abandoned, the pump ends without one.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="eventsSeen">The events the connection delivered before.</param>
    /// <returns>A task that completes when the pump ends.</returns>
    private async Task PumpAsync(StreamConnection connection, int eventsSeen)
    {
        int seen = eventsSeen;
        try
        {
            while (true)
            {
                StreamEvent? next = await connection.NextAsync();
                DateTimeOffset at = _clock.GetUtcNow();
                if (next is not { } streamEvent)
                {
                    _ = _signals.Writer.TryWrite(new StreamSignal(connection.Number, StreamSignalKind.Ended, null, null, seen, at));
                    return;
                }

                seen++;
                _ = _signals.Writer.TryWrite(new StreamSignal(connection.Number, StreamSignalKind.Event, streamEvent, null, seen, at));
            }
        }
        catch (Exception ex) when (!connection.IsAbandoned)
        {
            _ = _signals.Writer.TryWrite(
                new StreamSignal(connection.Number, StreamSignalKind.Failed, null, ex, seen, _clock.GetUtcNow()));
        }
    }

    /// <summary>Collects a finished connection attempt: its pump starts, or its failure is handled.</summary>
    /// <param name="now">The current instant.</param>
    /// <returns>A task that completes when the attempt is handled.</returns>
    /// <exception cref="Exception">A failure that ends the session (<see cref="StreamErrors.Fatal"/>).</exception>
    private async Task CollectConnectionAsync(DateTimeOffset now)
    {
        if (_connecting is not { IsCompleted: true } attempt)
        {
            return;
        }

        _connecting = null;
        OpenedStream opened;
        try
        {
            opened = await attempt;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StreamFailure failure = StreamErrors.Transient(ex) ?? throw StreamErrors.Fatal(ex, _settings.Window);
            Fail(failure, now);
            return;
        }

        _current = opened.Connection;
        _skew = opened.Skew;
        _lastSignOfLife = opened.Connection.OpenedAt;
        StartPump(opened.Connection, eventsSeen: 0);
    }

    /// <summary>Applies every waiting signal of the current connection; signals of abandoned connections are dropped.</summary>
    /// <param name="now">The current instant.</param>
    /// <exception cref="Exception">A failure that ends the session (<see cref="StreamErrors.Fatal"/>).</exception>
    private void DrainSignals(DateTimeOffset now)
    {
        while (_signals.Reader.TryRead(out StreamSignal? signal))
        {
            if (_current is not { } current || signal.Connection != current.Number)
            {
                continue;
            }

            switch (signal.Kind)
            {
                case StreamSignalKind.Event when signal.Event is { } streamEvent:
                    _attempt = 0;
                    _lastSignOfLife = signal.At;
                    _state.SetConnected(true);
                    if (_state.Notice is { Warning: true })
                    {
                        _state.SetNotice(null);
                    }

                    ApplyEvent(streamEvent, signal.At);
                    break;
                case StreamSignalKind.Ended when ReconnectPolicy.IsRoutineEnd(signal.EventsSeen, current.OpenedAt, signal.At):
                    // The server's end after 30 minutes: connect again at once, without a notice or a failure.
                    DropCurrent();
                    _reconnectDue = now;
                    break;
                case StreamSignalKind.Ended:
                    Fail(StreamErrors.Closed(), now);
                    break;
                case StreamSignalKind.Failed when signal.Error is { } error:
                    Fail(StreamErrors.Transient(error) ?? throw StreamErrors.Fatal(error, _settings.Window), now);
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>
    /// The background reads, in the order webhooks, deliveries, abuse reports, domains: each applies a finished read,
    /// then starts when it is due, and a read that finished at once is applied at once.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <param name="token">The session's token.</param>
    /// <returns>A task that completes when the reads are handled.</returns>
    private async Task StepReadsAsync(DateTimeOffset now, CancellationToken token)
    {
        await _webhooks.StepAsync(now, condition: true, token);
        await _deliveries.StepAsync(now, condition: HasActiveWebhook(), token);
        await _abuseReports.StepAsync(now, condition: true, token);
        await _domains.StepAsync(now, condition: _settings.Panel, token);
    }

    /// <summary>
    /// The stall check, a due reconnect, the <c>--stop-after</c> deadline and the expiry of a notice; and the clean-up of
    /// finished background work.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <param name="token">The session's token.</param>
    /// <returns><see cref="WatchEnd.StopAfter"/> when the deadline is reached, else <see langword="null"/>.</returns>
    private WatchEnd? StepTimers(DateTimeOffset now, CancellationToken token)
    {
        if (_current is not null && now - _lastSignOfLife >= _settings.IdleLimit)
        {
            Fail(StreamErrors.Stalled(_settings.IdleLimit), now);
        }

        if (_current is null && _connecting is null && _reconnectDue is DateTimeOffset due && now >= due)
        {
            _reconnectDue = null;
            _connections++;
            _connecting = StreamOpener.OpenAsync(_api, _settings, _clock, _skew, _connections, token);
        }

        if (_settings.StopAfter is TimeSpan stopAfter && now - _started >= stopAfter)
        {
            return WatchEnd.StopAfter;
        }

        if (_state.Notice is { ExpiresAt: DateTimeOffset expires } && now >= expires)
        {
            _state.SetNotice(null);
        }

        _ = _background.RemoveAll(task => task.IsCompleted && Observe(task));
        return null;
    }

    /// <summary>Reads every waiting key: q, Q and Escape quit; p and P pause or resume the panel; any other key is ignored.</summary>
    /// <param name="now">The current instant.</param>
    /// <returns><see cref="WatchEnd.Quit"/> for a quit key, else <see langword="null"/>.</returns>
    private WatchEnd? ReadKeys(DateTimeOffset now)
    {
        if (!_settings.ReadKeys)
        {
            return null;
        }

        while (_keys.TryReadKey(out ConsoleKeyInfo key))
        {
            if (key.Key == ConsoleKey.Escape || key.KeyChar is 'q' or 'Q')
            {
                return WatchEnd.Quit;
            }

            if (_settings.Panel && key.KeyChar is 'p' or 'P')
            {
                _state.TogglePause(WatchViewBuilder.Build(_state, _settings, now, _clock.LocalTimeZone));
            }
        }

        return null;
    }

    /// <summary>
    /// The <c>--verbose</c> lines (every tick when asked to) and the client notices: the panel shows a notice for
    /// <see cref="ClientNoticeLifetime"/> unless a stream notice is shown, the feed writes it as an Info line.
    /// </summary>
    /// <param name="now">The current instant.</param>
    private void FlushLog(DateTimeOffset now)
    {
        if (_writeVerboseEachTick)
        {
            foreach (string line in _log.TakeVerbose())
            {
                _writeVerbose(line);
            }
        }

        while (_log.TakeNotice() is { } text)
        {
            if (!_settings.Panel)
            {
                _sink.Report(new WatchNotice(Warning: false, text, ExpiresAt: null));
            }
            else if (_state.Notice is not { Warning: true })
            {
                _state.SetNotice(new WatchNotice(Warning: false, text, now + ClientNoticeLifetime));
            }
        }
    }

    /// <summary>
    /// Handles a failure of the stream the session recovers from: the connection is abandoned, and the next attempt is
    /// planned after the wait of <see cref="ReconnectPolicy.Wait"/>, with a notice that says when.
    /// </summary>
    /// <param name="failure">The failure.</param>
    /// <param name="now">The current instant.</param>
    private void Fail(StreamFailure failure, DateTimeOffset now)
    {
        DropCurrent();
        _state.SetConnected(false);
        _attempt++;

        DateTimeOffset due = now + ReconnectPolicy.Wait(failure, _attempt);
        _reconnectDue = due;
        WatchNotice notice = new(Warning: true, WatchTexts.TryAgain(failure.Reason, due, _clock.LocalTimeZone), ExpiresAt: null);
        _state.SetNotice(notice);
        _sink.Report(notice);
    }

    /// <summary>Abandons the current connection and closes it in the background.</summary>
    private void DropCurrent()
    {
        if (_current is not { } current)
        {
            return;
        }

        _current = null;
        current.Abandon();
        _background.Add(current.DisposeAsync().AsTask());
    }

    /// <summary>
    /// Applies a deliveries read; a delivery of a webhook the latest list does not hold makes the webhooks due at once,
    /// at most once per deliveries result.
    /// </summary>
    /// <param name="readout">The readout.</param>
    private void ApplyDeliveries(Readout<IReadOnlyList<WebhookDeliveryResponse>> readout)
    {
        _state.ApplyDeliveries(readout);
        if (readout is { State: ReadoutState.Read, Value: { } returned }
            && _state.Webhooks is { State: ReadoutState.Read, Value: { } listed })
        {
            HashSet<Guid> known = [.. listed.Select(webhook => webhook.Id)];
            if (returned.Any(delivery => !known.Contains(delivery.SubscriptionId)))
            {
                _webhooks.Forced = true;
            }
        }
    }

    /// <summary>Whether the latest webhooks list was read and holds an active webhook, so the deliveries are read.</summary>
    /// <returns><see langword="true"/> when the deliveries are read.</returns>
    private bool HasActiveWebhook() =>
        _state.Webhooks is { State: ReadoutState.Read, Value: { } listed } && listed.Any(webhook => webhook.IsActive);

    /// <summary>
    /// Ends the session: cancels its token, stops the sink, closes the current connection, awaits the outstanding work
    /// (ignoring its outcome), drops waiting keys of the panel and writes the held <c>--verbose</c> lines.
    /// </summary>
    /// <param name="session">The session's token source.</param>
    /// <returns>A task that completes when the session ended.</returns>
    private async Task EndAsync(CancellationTokenSource session)
    {
        await session.CancelAsync();
        _sink.Stop();

        if (_current is { } current)
        {
            _current = null;
            await current.DisposeAsync().AsTask().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (_connecting is { } attempt)
        {
            _connecting = null;
            await ((Task)attempt).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (attempt.IsCompletedSuccessfully)
            {
                await attempt.Result.Connection.DisposeAsync().AsTask().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        foreach (Task task in _background.Concat(_webhooks.Outstanding).Concat(_deliveries.Outstanding)
            .Concat(_abuseReports.Outstanding).Concat(_domains.Outstanding).ToArray())
        {
            await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _background.Clear();
        if (_settings.Panel && _settings.ReadKeys)
        {
            for (int dropped = 0; dropped < MaxDroppedKeys && _keys.TryReadKey(out _); dropped++)
            {
            }
        }

        _log.Release();
    }

    /// <summary>Observes the outcome of a finished task, so a failure the session no longer needs is not reported as unobserved.</summary>
    /// <param name="task">The finished task.</param>
    /// <returns><see langword="true"/>.</returns>
    private static bool Observe(Task task)
    {
        _ = task.Exception;
        return true;
    }

    /// <summary>One background read: its period, whether it runs, when it last started and whether it stopped for good.</summary>
    /// <typeparam name="T">The data read.</typeparam>
    /// <param name="period">How often the read is made.</param>
    /// <param name="read">Starts the read.</param>
    /// <param name="apply">Applies its readout.</param>
    private sealed class ReadSlot<T>(
        TimeSpan period,
        Func<CancellationToken, Task<Readout<T>>> read,
        Action<Readout<T>> apply)
    {
        /// <summary>The read in progress, or <see langword="null"/>.</summary>
        private Task<Readout<T>>? _running;

        /// <summary>When the read last started, or <see langword="null"/> before the first.</summary>
        private DateTimeOffset? _lastStart;

        /// <summary>Whether the read stopped for good: the server answered 403 or 404.</summary>
        private bool _stopped;

        /// <summary>Whether the read is due at once, whatever its period says.</summary>
        public bool Forced { get; set; }

        /// <summary>The read in progress, when there is one, for the end of the session.</summary>
        public IEnumerable<Task> Outstanding => _running is null ? [] : [_running];

        /// <summary>Applies a finished read, then starts the read when it is due and applies it when it finished at once.</summary>
        /// <param name="now">The current instant.</param>
        /// <param name="condition">Whether the read may start at all now.</param>
        /// <param name="token">The session's token.</param>
        /// <returns>A task that completes when the read is handled.</returns>
        public async Task StepAsync(DateTimeOffset now, bool condition, CancellationToken token)
        {
            await CollectAsync();
            if (!condition || _running is not null || _stopped)
            {
                return;
            }

            if (!Forced && _lastStart is DateTimeOffset last && now < last + period)
            {
                return;
            }

            Forced = false;
            _lastStart = now;
            _running = read(token);
            await CollectAsync();
        }

        /// <summary>Applies the read when it finished; a failure that ends the session is thrown.</summary>
        /// <returns>A task that completes when the read is handled.</returns>
        private async Task CollectAsync()
        {
            if (_running is not { IsCompleted: true } finished)
            {
                return;
            }

            _running = null;
            Readout<T> readout = await finished;
            if (readout.State == ReadoutState.NotVisible)
            {
                _stopped = true;
            }

            apply(readout);
        }
    }
}
