using System.Threading.Channels;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>A clock that stands still. A wait on it ends when the test says so.</summary>
internal sealed class StepClock : TimeProvider
{
    /// <summary>How long a test waits for the service, so that an error in it does not hold the whole run.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly Channel<Wait> _waits = Channel.CreateUnbounded<Wait>();
    private long _now;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _now);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Wait wait = new(dueTime, () => callback(state));
        _ = _waits.Writer.TryWrite(wait);
        return wait;
    }

    /// <summary>Completes when the service waits again.</summary>
    internal async Task WaitedForAsync() => _ = await _waits.Reader.WaitToReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);

    /// <summary>Ends the next waits, and says how many seconds each of them had.</summary>
    internal async Task<int[]> EndWaitsAsync(int count)
    {
        int[] seconds = new int[count];

        for (int i = 0; i < count; i++)
        {
            Wait wait = await _waits.Reader.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);
            seconds[i] = (int)wait.Length.TotalSeconds;
            _ = Interlocked.Add(ref _now, wait.Length.Ticks);
            wait.End();
        }

        return seconds;
    }

    private sealed record Wait(TimeSpan Length, Action End) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
