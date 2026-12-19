using Kyberware.Cli.Tests.Infrastructure;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// A clock for the timing tests of <c>kyberware watch</c>: its time moves only when the session waits
/// (<see cref="DelayAsync"/> advances it by the wait and yields), so backoffs, polls, stalls and
/// <c>--stop-after</c> are tested in virtual time. Actions can be scheduled at an instant, for example a key press or
/// the end of a stream body; they run on the waiting thread as soon as the time reaches them. Thread-safe, because the
/// pumps of the stream read the clock on other threads.
/// </summary>
internal sealed class VirtualTime : TimeProvider
{
    /// <summary>Guards the time and the scheduled actions.</summary>
    private readonly Lock _gate = new();

    /// <summary>The scheduled actions, in the order they were scheduled.</summary>
    private readonly List<(DateTimeOffset At, Action Action)> _scheduled = [];

    /// <summary>The current instant.</summary>
    private DateTimeOffset _now;

    /// <summary>Creates the clock at <see cref="FixedTimeProvider.DefaultNow"/> (2026-12-01T12:00:00Z).</summary>
    public VirtualTime()
        : this(FixedTimeProvider.DefaultNow)
    {
    }

    /// <summary>Creates the clock at an instant.</summary>
    /// <param name="start">The instant.</param>
    public VirtualTime(DateTimeOffset start)
    {
        _now = start;
        Start = start;
    }

    /// <summary>The instant the clock started at.</summary>
    public DateTimeOffset Start { get; }

    /// <summary>The local time zone; UTC unless a test sets another.</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

    /// <summary>How many waits the session asked for.</summary>
    public int Waits { get; private set; }

    /// <inheritdoc/>
    public override TimeZoneInfo LocalTimeZone => Zone;

    /// <summary>The time since <see cref="Start"/>.</summary>
    public TimeSpan Elapsed => GetUtcNow() - Start;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    /// <summary>Schedules an action at a time after <see cref="Start"/>.</summary>
    /// <param name="after">The time after the start.</param>
    /// <param name="action">The action.</param>
    public void At(TimeSpan after, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            _scheduled.Add((Start + after, action));
        }
    }

    /// <summary>
    /// The wait of the session: advances the time by the wait, runs the actions that are due, and yields, so work on
    /// other threads can go on.
    /// </summary>
    /// <param name="wait">The wait.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when the time has moved.</returns>
    public async Task DelayAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<Action> due = [];
        lock (_gate)
        {
            Waits++;
            _now += wait;
            for (int i = 0; i < _scheduled.Count; i++)
            {
                if (_scheduled[i].At <= _now)
                {
                    due.Add(_scheduled[i].Action);
                    _scheduled.RemoveAt(i);
                    i--;
                }
            }
        }

        foreach (Action action in due)
        {
            action();
        }

        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
    }
}
