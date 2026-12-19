using Kyberware.Cli.Watch;

namespace Kyberware.Cli.Tests.Watch;

public sealed class ReconnectPolicyTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 16)]
    [InlineData(6, 30)]
    [InlineData(7, 30)]
    [InlineData(1000, 30)]
    public void The_backoff_doubles_up_to_30_seconds(int attempt, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), ReconnectPolicy.Backoff(attempt));
    }

    [Fact]
    public void An_attempt_below_1_has_no_backoff()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReconnectPolicy.Backoff(0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public void Too_many_streams_wait_30_seconds_at_any_attempt(int attempt)
    {
        StreamFailure failure = new(StreamFailureKind.TooManyStreams, WatchTexts.TooManyStreams, null);

        Assert.Equal(TimeSpan.FromSeconds(30), ReconnectPolicy.Wait(failure, attempt));
    }

    [Theory]
    [InlineData(nameof(StreamFailureKind.RateLimited), 1, 45, 45)]
    [InlineData(nameof(StreamFailureKind.RateLimited), 6, 5, 30)]
    [InlineData(nameof(StreamFailureKind.RateLimited), 1, 300, 120)]
    [InlineData(nameof(StreamFailureKind.HttpStatus), 3, 5, 5)]
    [InlineData(nameof(StreamFailureKind.HttpStatus), 4, 5, 8)]
    [InlineData(nameof(StreamFailureKind.HttpStatus), 1, 121, 120)]
    public void A_retry_after_is_honoured_up_to_120_seconds_and_never_below_the_backoff(
        string kind,
        int attempt,
        int retryAfter,
        int expected)
    {
        StreamFailure failure = new(Enum.Parse<StreamFailureKind>(kind), "The server answered HTTP 503.", TimeSpan.FromSeconds(retryAfter));

        Assert.Equal(TimeSpan.FromSeconds(expected), ReconnectPolicy.Wait(failure, attempt));
    }

    [Theory]
    [InlineData(nameof(StreamFailureKind.RateLimited))]
    [InlineData(nameof(StreamFailureKind.HttpStatus))]
    [InlineData(nameof(StreamFailureKind.NoAnswer))]
    [InlineData(nameof(StreamFailureKind.Dropped))]
    [InlineData(nameof(StreamFailureKind.Closed))]
    [InlineData(nameof(StreamFailureKind.Stalled))]
    public void Without_a_retry_after_the_backoff_applies(string kind)
    {
        StreamFailure failure = new(Enum.Parse<StreamFailureKind>(kind), "reason", null);

        Assert.Equal(TimeSpan.FromSeconds(4), ReconnectPolicy.Wait(failure, 3));
    }

    [Fact]
    public void A_retry_after_of_a_failure_without_an_answer_is_not_used()
    {
        StreamFailure failure = new(StreamFailureKind.Dropped, WatchTexts.BrokeOffReason, TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromSeconds(1), ReconnectPolicy.Wait(failure, 1));
    }

    [Theory]
    [InlineData(2, 21)]
    [InlineData(5, 30)]
    [InlineData(60, 195)]
    public void The_idle_limit_is_three_intervals_and_15_seconds(int interval, int expected)
    {
        Assert.Equal(TimeSpan.FromSeconds(expected), ReconnectPolicy.IdleLimit(TimeSpan.FromSeconds(interval)));
    }

    [Theory]
    [InlineData(0, 120, false)]
    [InlineData(1, 59, false)]
    [InlineData(1, 60, true)]
    [InlineData(360, 1800, true)]
    public void A_clean_end_is_routine_after_an_event_and_60_seconds(int events, int seconds, bool routine)
    {
        DateTimeOffset opened = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(routine, ReconnectPolicy.IsRoutineEnd(events, opened, opened + TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void The_constants_are_those_of_the_spec()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), ReconnectPolicy.RoutineMinimum);
        Assert.Equal(TimeSpan.FromSeconds(30), ReconnectPolicy.TooManyStreamsWait);
        Assert.Equal(TimeSpan.FromSeconds(120), ReconnectPolicy.MaxRetryAfter);
    }
}
