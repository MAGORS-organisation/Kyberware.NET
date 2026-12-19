namespace Kyberware.Cli.Watch;

/// <summary>How a connection of the live stream failed in a way the session recovers from (<see cref="StreamFailure"/>).</summary>
internal enum StreamFailureKind
{
    /// <summary>
    /// A <see cref="CliException"/> with exit code 1 that is not a redirect: no answer, an answer that is not an
    /// event stream, an unreadable event, or the token source's exit 1.
    /// </summary>
    NoAnswer,

    /// <summary>HTTP 408 or a 5xx answer.</summary>
    HttpStatus,

    /// <summary>HTTP 429 <c>too-many-streams</c>: the workspace has as many open streams as the server allows.</summary>
    TooManyStreams,

    /// <summary>Any other HTTP 429: the server's rate limit.</summary>
    RateLimited,

    /// <summary>The body broke off.</summary>
    Dropped,

    /// <summary>The body ended cleanly, but without an event or sooner than the routine end.</summary>
    Closed,

    /// <summary>No event arrived within the idle limit.</summary>
    Stalled,
}
