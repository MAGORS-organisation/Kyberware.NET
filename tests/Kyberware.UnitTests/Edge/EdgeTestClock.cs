namespace Kyberware.UnitTests.Edge;

/// <summary>
/// A clock the test drives. Engine code may not read the machine clock;
/// a test that depends on wall-clock time is a defect for the same reason.
/// </summary>
internal sealed class EdgeTestClock : TimeProvider
{
    internal EdgeTestClock(DateTimeOffset now) => Now = now;

    /// <summary>The instant every call to <see cref="GetUtcNow"/> returns.</summary>
    internal DateTimeOffset Now { get; set; }

    /// <summary>How many times faster than the machine clock the time limits of the code under test end.</summary>
    internal double TimerSpeed { get; init; } = 1;

    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? dueTime / TimerSpeed : dueTime, period);
}
