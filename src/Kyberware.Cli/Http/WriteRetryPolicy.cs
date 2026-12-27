using System.Net;

using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Http;

/// <summary>
/// When a request is sent again, and after how long: the write retries of
/// <see cref="KyberwareApiClient"/> for requests that carry an <c>Idempotency-Key</c>, and the rate
/// limit waits of <c>GetAsync(…, retryOnRateLimit: true)</c> and of the later pages of a list.
/// </summary>
/// <remarks>
/// <para>
/// A write is sent again only when the server cannot have acted on it, or when the idempotency key
/// makes a second delivery harmless: no answer at all, 502, 503 or 504, 429 with a short
/// <c>Retry-After</c>, and 409 <c>idempotency-conflict</c> with <c>reason=in_progress</c>. Never on
/// <c>different_request</c>, another 4xx or 500. A write that is not repeat-safe
/// (<see cref="WriteReplay.NotProcessedOnly"/>) is sent again only after a 429, which the server answers before it
/// acts on the request.
/// </para>
/// <para>
/// The wait is the server's <c>Retry-After</c> when it is present; a <c>Retry-After</c> longer than
/// <see cref="MaxRetryAfter"/> means no retry at all, except for one of many reads
/// (<see cref="MaxPageRetryAfter"/>). Without one the wait is 1 second before the second attempt and
/// 3 seconds before the third, 5 seconds for a rate limit and 2 seconds for an earlier attempt that is
/// still running.
/// </para>
/// </remarks>
internal static class WriteRetryPolicy
{
    /// <summary>The most attempts of one request, the first one included.</summary>
    public const int MaxAttempts = 3;

    /// <summary>The longest <c>Retry-After</c> the CLI waits out; a longer one ends the retries.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest <c>Retry-After</c> the CLI waits out for a later page of a list, and for the lookup of one of many rows.
    /// The server counts the requests of one minute, so its rate limit never asks for more, and a fast reader is often asked
    /// for almost all of it.
    /// </summary>
    public static readonly TimeSpan MaxPageRetryAfter = TimeSpan.FromSeconds(60);

    /// <summary>The wait after a 429 without <c>Retry-After</c>.</summary>
    public static readonly TimeSpan RateLimitWait = TimeSpan.FromSeconds(5);

    /// <summary>The wait after a 409 <c>in_progress</c> without <c>Retry-After</c>.</summary>
    public static readonly TimeSpan InProgressWait = TimeSpan.FromSeconds(2);

    /// <summary>The wait before the second attempt after a missing answer or a 502, 503 or 504.</summary>
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(1);

    /// <summary>The wait before the third attempt after a missing answer or a 502, 503 or 504.</summary>
    public static readonly TimeSpan SecondBackoff = TimeSpan.FromSeconds(3);

    /// <summary>The <c>reason</c> of a 409 <c>idempotency-conflict</c> whose first attempt still runs.</summary>
    public const string InProgressReason = "in_progress";

    /// <summary>Decides whether a failed attempt is sent again, and after how long.</summary>
    /// <param name="attempt">The number of the attempt that just failed, starting at 1.</param>
    /// <param name="status">The HTTP status of the answer, or <see langword="null"/> when there was none.</param>
    /// <param name="problem">The problem document of the answer, or <see langword="null"/>.</param>
    /// <param name="retryAfter">The wait the <c>Retry-After</c> header asked for, or <see langword="null"/>.</param>
    /// <param name="noResponse">
    /// <see langword="true"/> when no answer arrived: the connection failed or the request timed out
    /// without the caller cancelling it.
    /// </param>
    /// <param name="replay">
    /// Which failures may be sent again: <see cref="WriteReplay.Safe"/>, the default, for the whole policy;
    /// <see cref="WriteReplay.NotProcessedOnly"/> for a 429 only (its <c>Retry-After</c> up to
    /// <see cref="MaxRetryAfter"/>, else <see cref="RateLimitWait"/>).
    /// </param>
    /// <param name="longest">The longest <c>Retry-After</c> to wait out; <see cref="MaxRetryAfter"/> when absent.</param>
    /// <returns>The wait before the next attempt, or <see langword="null"/> to stop retrying.</returns>
    public static TimeSpan? NextDelay(
        int attempt,
        HttpStatusCode? status,
        ApiProblem? problem,
        TimeSpan? retryAfter,
        bool noResponse,
        WriteReplay replay = WriteReplay.Safe,
        TimeSpan? longest = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

        if (attempt >= MaxAttempts)
        {
            return null;
        }

        if (retryAfter is TimeSpan asked && asked > (longest ?? MaxRetryAfter))
        {
            return null;
        }

        // A write that is not repeat-safe may have been processed by every attempt the server did not refuse
        // before acting on it; only a rate limit says that it did nothing.
        if (replay == WriteReplay.NotProcessedOnly)
        {
            return !noResponse && status == HttpStatusCode.TooManyRequests ? retryAfter ?? RateLimitWait : null;
        }

        if (noResponse)
        {
            return Backoff(attempt);
        }

        return status switch
        {
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout =>
                retryAfter ?? Backoff(attempt),
            HttpStatusCode.TooManyRequests => retryAfter ?? RateLimitWait,
            HttpStatusCode.Conflict when IsInProgress(problem) => retryAfter ?? InProgressWait,
            _ => null,
        };
    }

    /// <summary>Whether an answer is a 409 <c>idempotency-conflict</c> whose first attempt is still running.</summary>
    /// <param name="problem">The problem document of a 409 answer.</param>
    /// <returns><see langword="true"/> for <c>reason=in_progress</c>.</returns>
    public static bool IsInProgress(ApiProblem? problem) =>
        problem is not null
        && string.Equals(problem.Type, ProblemCodes.IdempotencyConflict, StringComparison.Ordinal)
        && string.Equals(problem.GetExtensionString("reason"), InProgressReason, StringComparison.Ordinal);

    /// <summary>The wait without a <c>Retry-After</c>: 1 second, then 3 seconds.</summary>
    /// <param name="attempt">The number of the attempt that just failed.</param>
    /// <returns>The wait.</returns>
    private static TimeSpan Backoff(int attempt) => attempt == 1 ? FirstBackoff : SecondBackoff;
}
