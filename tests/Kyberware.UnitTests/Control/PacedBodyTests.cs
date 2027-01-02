using Kyberware.Control.Features.Analytics;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>How long an export waits for a client that reads slowly.</summary>
public sealed class PacedBodyTests : IDisposable
{
    private const int Part = 32 * 1024;

    private readonly ManualClock _clock = new();
    private readonly SlowClient _client = new();
    private int _ends;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task AClientThatTakesNothing_LosesTheExport_AfterThirtySeconds()
    {
        await using PacedBody body = Body();
        Task write = body.WriteAsync(new byte[Part], Ct).AsTask();

        _clock.Advance(TimeSpan.FromSeconds(29.9));
        Assert.Equal(0, _ends);
        _clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Equal(1, _ends);
        _client.Take();
        await write;
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(60, true)]
    [InlineData(70, false)]
    [InlineData(1000, false)]
    public async Task TheAverageSpeedOfTheClient_Decides(int kibibytesPerSecond, bool isTooSlow)
    {
        await using PacedBody body = Body();
        TimeSpan forOnePart = TimeSpan.FromSeconds(32.0 / kibibytesPerSecond);

        for (TimeSpan time = TimeSpan.Zero; time < TimeSpan.FromMinutes(10) && _ends == 0; time += forOnePart)
        {
            await TakeAsync(body.WriteAsync(new byte[Part], Ct).AsTask(), forOnePart);
        }

        Assert.Equal(isTooSlow ? 1 : 0, _ends);
    }

    /// <summary>A group of a Parquet file is one large write. The client shows only during the write that it is fast enough.</summary>
    [Fact]
    public async Task ALargeWrite_CountsPartByPart()
    {
        await using PacedBody body = Body();
        Task write = body.WriteAsync(new byte[100 * Part], Ct).AsTask();

        await TakeAsync(write, TimeSpan.FromSeconds(0.4));

        Assert.Equal(0, _ends);
        Assert.Equal(100, _client.Parts);
    }

    [Fact]
    public async Task TheTimeOfAQuery_DoesNotCount()
    {
        await using PacedBody body = Body();

        for (int i = 0; i < 50; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            await TakeAsync(body.WriteAsync(new byte[10], Ct).AsTask(), TimeSpan.FromSeconds(0.5));
            await TakeAsync(body.FlushAsync(Ct), TimeSpan.Zero);
        }

        Assert.Equal(0, _ends);
    }

    private PacedBody Body() => new(_client, _clock, () => _ends++);

    private async Task TakeAsync(Task write, TimeSpan forOnePart)
    {
        while (!write.IsCompleted && _ends == 0)
        {
            _clock.Advance(forOnePart);
            _client.Take();
        }

        _client.TakeAll();
        await write;
    }

    /// <summary>A connection whose writes end when the client takes them.</summary>
    private sealed class SlowClient : MemoryStream
    {
        private TaskCompletionSource? _write;
        private bool _takesAll;

        public int Parts { get; private set; }

        public void Take() => _write?.TrySetResult();

        public void TakeAll()
        {
            _takesAll = true;
            Take();
            _takesAll = false;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.InRange(buffer.Length, 1, Part);
            Parts++;
            _write = new TaskCompletionSource();

            return _takesAll ? ValueTask.CompletedTask : new ValueTask(_write.Task);
        }
    }

    /// <summary>A clock whose timers end only when the test moves it.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new(this, () => callback(state));
            _ = timer.Change(dueTime, period);
            _timers.Add(timer);

            return timer;
        }

        public void Advance(TimeSpan time)
        {
            _now += time.Ticks;

            foreach (ManualTimer timer in _timers.Where(timer => timer.Due <= _now).ToArray())
            {
                timer.Due = long.MaxValue;
                timer.End();
            }
        }

        private sealed class ManualTimer(ManualClock clock, Action end) : ITimer
        {
            public long Due { get; set; } = long.MaxValue;

            public Action End { get; } = end;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock._now + dueTime.Ticks;

                return true;
            }

            public void Dispose() => _ = clock._timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();

                return ValueTask.CompletedTask;
            }
        }
    }
}
