using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// How a failure of the live stream is handled: what a session recovers from by connecting again
/// (<see cref="Transient"/>), and what a failure that ends the command says (<see cref="Fatal"/>).
/// </summary>
/// <remarks>
/// <para>
/// Recovered from: HTTP 408, 429 and 5xx; a body that broke off; every <see cref="CliException"/> with exit code 1
/// that is not a redirect or a server that is too old (no answer, an answer that is not an event stream, an unreadable
/// event, the token source's exit 1 when the identity provider cannot be reached). Everything else ends the session: a
/// refused credential or permission, a missing route, a refused request, a redirect, a server that is too old, and a
/// sign-in that cannot be renewed (the token source's exit 4 or 5), so no reconnect keeps asking the identity provider.
/// </para>
/// <para>
/// The background reads of the session use the same test for their <see cref="CliException"/>s (<see cref="WatchReads"/>).
/// </para>
/// </remarks>
internal static class StreamErrors
{
    /// <summary>The query name the server's field error for a window that starts too late is listed under.</summary>
    private const string FromField = "from";

    /// <summary>
    /// The failure a session recovers from by connecting again, or <see langword="null"/> for one that ends it.
    /// </summary>
    /// <param name="exception">The failure of a connection or of a background read.</param>
    /// <returns>The failure with its notice reason and <c>Retry-After</c>, or <see langword="null"/>.</returns>
    public static StreamFailure? Transient(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            CliException { ExitCode: ExitCodes.ServerError, IsRedirect: false, IsServerTooOld: false } failure =>
                new StreamFailure(StreamFailureKind.NoAnswer, TerminalText.SplitLines(failure.Message)[0], null),
            CliException => null,
            KyberwareApiException { StatusCode: 429 } refused when IsTooManyStreams(refused) =>
                new StreamFailure(StreamFailureKind.TooManyStreams, WatchTexts.TooManyStreams, null),
            KyberwareApiException { StatusCode: 429 } refused =>
                new StreamFailure(StreamFailureKind.RateLimited, WatchTexts.RateLimitReason, refused.RetryAfter),
            KyberwareApiException { StatusCode: 408 or >= 500 } refused =>
                new StreamFailure(StreamFailureKind.HttpStatus, WatchTexts.ServerAnswered(refused.StatusCode), refused.RetryAfter),
            KyberwareApiException => null,
            IOException or HttpRequestException => new StreamFailure(StreamFailureKind.Dropped, WatchTexts.BrokeOffReason, null),
            _ => null,
        };
    }

    /// <summary>
    /// What the command ends with after a failure of the stream that is not recovered from: E1 for 404,
    /// <see cref="AccessDenied.ReadAnalytics"/> for 403, E3 for a 400 that lists a field error under <c>from</c>,
    /// E4 for too many streams; any other failure as it is (the translator words an API failure).
    /// </summary>
    /// <remarks>
    /// A 404 about the path (<see cref="KyberwareApiException.IsUnknownPath"/>) has exit code 1, as for each other command:
    /// the server does not have the operation.
    /// </remarks>
    /// <param name="exception">The failure.</param>
    /// <param name="window">The moving window, which E3 names.</param>
    /// <returns>The exception to throw.</returns>
    public static Exception Fatal(Exception exception, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            KyberwareApiException { StatusCode: 404 } missing => new CliException(
                WatchTexts.NoStream,
                missing.IsUnknownPath ? ExitCodes.ServerError : ExitCodes.NotFound,
                WatchTexts.NoStreamHint,
                missing),
            KyberwareApiException { StatusCode: 403 } refused => AccessDenied.ReadAnalytics(refused),
            KyberwareApiException refused when IsFromError(refused) =>
                new CliException(WatchTexts.ClockAhead(window), ExitCodes.InvalidData, WatchTexts.ClockAheadHint, refused),
            KyberwareApiException refused when IsTooManyStreams(refused) =>
                new CliException(WatchTexts.TooManyStreams, ExitCodes.ServerError, WatchTexts.TooManyStreamsHint, refused),
            _ => exception,
        };
    }

    /// <summary>The failure of a connection that ended cleanly without an event or sooner than the routine end.</summary>
    /// <returns>The failure.</returns>
    public static StreamFailure Closed() => new(StreamFailureKind.Closed, WatchTexts.ClosedReason, null);

    /// <summary>The failure of a connection that stayed silent for the idle limit.</summary>
    /// <param name="idleLimit">The idle limit.</param>
    /// <returns>The failure.</returns>
    public static StreamFailure Stalled(TimeSpan idleLimit) => new(StreamFailureKind.Stalled, WatchTexts.Stalled(idleLimit), null);

    /// <summary>
    /// E6: the server sent a snapshot that is not the expected JSON object, or an event larger than
    /// <see cref="EventSizeLimit.MaxEventBytes"/>.
    /// </summary>
    /// <param name="cause">The failure that showed it, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    public static CliException Unreadable(Exception? cause = null) =>
        new(WatchTexts.Unreadable, ExitCodes.ServerError, KyberwareApiClient.VersionHint, cause);

    /// <summary>E7: the first connection ended before its first snapshot.</summary>
    /// <param name="cause">How it ended, for example <see cref="WatchTexts.ServerClosedIt"/>.</param>
    /// <param name="inner">The failure that ended it, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    public static CliException FirstNumbersMissing(string cause, Exception? inner) =>
        new(WatchTexts.FirstNumbersMissing(cause), ExitCodes.ServerError, WatchTexts.FirstNumbersMissingHint, inner);

    /// <summary>
    /// Whether an answer is the 400 a client clock ahead of the server's by more than the window gets: a problem that
    /// lists a field error under <c>from</c>.
    /// </summary>
    /// <param name="exception">The answer.</param>
    /// <returns><see langword="true"/> for such a 400.</returns>
    public static bool IsFromError(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is { StatusCode: 400, Problem: { } problem }
            && problem.Errors.Keys.Any(field => string.Equals(field, FromField, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether an answer is the 429 <c>too-many-streams</c> of the stream route.</summary>
    /// <param name="exception">The answer.</param>
    /// <returns><see langword="true"/> for too many open streams.</returns>
    private static bool IsTooManyStreams(KyberwareApiException exception) =>
        exception is { StatusCode: 429, Problem.Type: ProblemCodes.TooManyStreams };
}
