namespace Kyberware.Cli.Watch;

/// <summary>A failure of the live stream the session recovers from by connecting again (<see cref="StreamErrors.Transient"/>).</summary>
/// <param name="Kind">What failed.</param>
/// <param name="Reason">The sentence the notice starts with, for example <c>The live stream broke off.</c></param>
/// <param name="RetryAfter">The wait the server's <c>Retry-After</c> asked for, or <see langword="null"/>.</param>
internal sealed record StreamFailure(StreamFailureKind Kind, string Reason, TimeSpan? RetryAfter);
