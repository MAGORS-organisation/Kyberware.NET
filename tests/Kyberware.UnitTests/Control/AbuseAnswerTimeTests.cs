using System.Globalization;

using Kyberware.Control.Features.Abuse;
using Kyberware.Domain.Contracts;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>A report about a link that exists needs more work, and the time of the answer must not tell it.</summary>
public sealed class AbuseAnswerTimeTests
{
    private static readonly AbuseReportResponse Answer = new() { Id = Guid.Empty, Status = "new", CreatedAt = DateTimeOffset.UnixEpoch };

    /// <param name="work">How long the look-up and the transaction took, in milliseconds.</param>
    /// <param name="wait">The rest of the minimum time.</param>
    [Theory]
    [InlineData(0, 500)]
    [InlineData(3, 497)]
    [InlineData(120, 380)]
    [InlineData(500, null)]
    [InlineData(900, null)]
    public async Task EachAnswer_LeavesAfterTheSameTime(int work, int? wait)
    {
        WaitingClock clock = new();
        long start = clock.GetTimestamp();
        clock.Pass(work);

        Task<Microsoft.AspNetCore.Http.IResult> answer = SubmitAbuseReport.AcceptedAsync(Answer, start, clock, TestContext.Current.CancellationToken);

        Assert.Equal(wait is null, answer.IsCompleted);
        Assert.Equal(wait?.ToString(CultureInfo.InvariantCulture), clock.Wait?.TotalMilliseconds.ToString(CultureInfo.InvariantCulture));
        clock.EndWait();
        _ = await answer;
    }

    [Fact]
    public async Task AClientThatHangsUp_EndsTheWait()
    {
        WaitingClock clock = new();
        using CancellationTokenSource aborted = new();
        Task<Microsoft.AspNetCore.Http.IResult> answer = SubmitAbuseReport.AcceptedAsync(Answer, clock.GetTimestamp(), clock, aborted.Token);

        await aborted.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
    }

    /// <summary>A clock that a test moves, and on which a wait ends when the test says so.</summary>
    private sealed class WaitingClock : TimeProvider
    {
        private long _now;
        private Action? _end;

        internal TimeSpan? Wait { get; private set; }

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Wait = dueTime;
            _end = () => callback(state);

            return base.CreateTimer(static _ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        internal void Pass(int milliseconds) => _now += milliseconds;

        internal void EndWait() => _end?.Invoke();
    }
}
