namespace Kyberware.Cli.Credentials;

/// <summary>
/// Hands out the sign-in token of a token session (single sign-on) for each request and renews it.
/// <see cref="Http.KyberwareApiClient"/> asks for the token before every attempt of a request and once more after
/// a 401.
/// </summary>
/// <remarks>
/// <para>
/// Implementations are safe for concurrent calls: one renewal runs at a time, and concurrent callers await it.
/// They write nothing themselves: their <c>--verbose</c> lines go to <see cref="TokenSourceLog.Verbose"/> and their
/// renewal notes to <see cref="TokenSourceLog.Notice"/> of the call. A token never appears in a line, a message or
/// <see cref="object.ToString"/>.
/// </para>
/// <para>
/// An exception from either method (a <see cref="CliException"/> with exit code 4, 1 or 5, or a cancellation)
/// propagates through the client as the same instance: it ends the request, is never retried, and is never worded
/// as a network failure.
/// </para>
/// </remarks>
internal interface IAccessTokenSource
{
    /// <summary>The token to send now; renewed first when it expires within 60 seconds.</summary>
    /// <param name="log">The callbacks of the calling client.</param>
    /// <param name="cancellationToken">Cancels the renewal.</param>
    /// <returns>The token, without the <c>Bearer</c> scheme.</returns>
    /// <exception cref="CliException">
    /// There is no session: not signed in, or the renewal was refused (exit code <see cref="ExitCodes.Unauthorized"/>).
    /// </exception>
    Task<string> GetAsync(TokenSourceLog log, CancellationToken cancellationToken);

    /// <summary>A new token after the server answered 401 to a request that carried <paramref name="rejected"/>.</summary>
    /// <param name="rejected">The token the refused request carried.</param>
    /// <param name="log">The callbacks of the calling client.</param>
    /// <param name="cancellationToken">Cancels the renewal.</param>
    /// <returns>
    /// The new token (or the one another caller renewed meanwhile), or <see langword="null"/> when there is none; the
    /// 401 then stands.
    /// </returns>
    Task<string?> RenewAsync(string rejected, TokenSourceLog log, CancellationToken cancellationToken);
}
