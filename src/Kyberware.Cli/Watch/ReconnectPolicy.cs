namespace Kyberware.Cli.Watch;

/// <summary>
/// When the session connects again after the live stream failed or ended, and when a connection counts as dead.
/// </summary>
/// <remarks>
/// The waits grow 1, 2, 4, 8, 16, then 30 seconds for every later failure, without jitter (at most 10 streams per
/// workspace share the server) and without a limit on attempts: q, Ctrl+C or <c>--stop-after</c> end a session that
/// cannot connect. Too many open streams wait 30 seconds; a server's <c>Retry-After</c> is honoured up to 2 minutes.
/// </remarks>
internal static class ReconnectPolicy
{
    /// <summary>
    /// How long a connection has to last before a clean end counts as routine: the server ends every stream after 30
    /// minutes, and an earlier end without reason must not make the session connect in a tight loop.
    /// </summary>
    public static readonly TimeSpan RoutineMinimum = TimeSpan.FromSeconds(60);

    /// <summary>The wait after <c>too-many-streams</c> when the answer has no <c>Retry-After</c>, for example because a proxy removed it.</summary>
    public static readonly TimeSpan TooManyStreamsWait = TimeSpan.FromSeconds(30);

    /// <summary>The longest <c>Retry-After</c> that is honoured.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(120);

    /// <summary>The longest wait of the backoff.</summary>
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    /// <summary>The extra time the idle limit allows on top of three intervals, for a slow count on the server.</summary>
    private static readonly TimeSpan IdleSlack = TimeSpan.FromSeconds(15);

    /// <summary>The number of intervals without an event after which a connection counts as dead.</summary>
    private const int IdleIntervals = 3;

    /// <summary>The wait before the next connection after a number of failures since the last event.</summary>
    /// <param name="attempt">The failures since the last event, from 1.</param>
    /// <returns>1, 2, 4, 8, 16 seconds, then 30 seconds for every later attempt.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="attempt"/> is below 1.</exception>
    public static TimeSpan Backoff(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

        return attempt <= 5 ? TimeSpan.FromSeconds(1 << (attempt - 1)) : MaxBackoff;
    }

    /// <summary>The wait before the next connection after a failure.</summary>
    /// <param name="failure">The failure.</param>
    /// <param name="attempt">The failures since the last event, this one included.</param>
    /// <returns>
    /// <see cref="TooManyStreamsWait"/> for too many streams; for a rate limit, 408 or 5xx the longer of the backoff and
    /// the <c>Retry-After</c> (at most <see cref="MaxRetryAfter"/>); the backoff otherwise.
    /// </returns>
    public static TimeSpan Wait(StreamFailure failure, int attempt)
    {
        ArgumentNullException.ThrowIfNull(failure);

        TimeSpan backoff = Backoff(attempt);
        if (failure.Kind == StreamFailureKind.TooManyStreams)
        {
            return TooManyStreamsWait;
        }

        if (failure is { Kind: StreamFailureKind.RateLimited or StreamFailureKind.HttpStatus, RetryAfter: TimeSpan retryAfter })
        {
            TimeSpan asked = retryAfter < MaxRetryAfter ? retryAfter : MaxRetryAfter;
            return asked > backoff ? asked : backoff;
        }

        return backoff;
    }

    /// <summary>
    /// How long a connection may stay silent before it counts as dead: three intervals and 15 seconds, because the
    /// server sends one event per poll and a slow count delays it (21 seconds for 2 seconds, 30 for 5, 195 for 60).
    /// </summary>
    /// <param name="interval">The interval of the server's polls.</param>
    /// <returns>The idle limit.</returns>
    public static TimeSpan IdleLimit(TimeSpan interval) => (interval * IdleIntervals) + IdleSlack;

    /// <summary>
    /// Whether a clean end of a connection is the server's routine end: at least one event, and at least
    /// <see cref="RoutineMinimum"/> after the connection opened.
    /// </summary>
    /// <param name="eventsSeen">The events the connection delivered.</param>
    /// <param name="openedAt">When the connection opened.</param>
    /// <param name="endedAt">When its body ended.</param>
    /// <returns><see langword="true"/> for a routine end, which connects again at once without a notice.</returns>
    public static bool IsRoutineEnd(int eventsSeen, DateTimeOffset openedAt, DateTimeOffset endedAt) =>
        eventsSeen > 0 && endedAt - openedAt >= RoutineMinimum;
}
