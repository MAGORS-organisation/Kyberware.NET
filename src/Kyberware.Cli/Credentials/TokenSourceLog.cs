namespace Kyberware.Cli.Credentials;

/// <summary>
/// Where an <see cref="IAccessTokenSource"/> writes the lines of one call: the callbacks of the
/// <see cref="Http.KyberwareApiClient"/> that called it. The source writes nothing itself, so its lines appear where
/// the client's own lines appear, and a diagnostics route catches them too.
/// </summary>
/// <param name="Verbose">
/// Receives the <c>--verbose</c> lines, such as the requests to the identity provider, or <see langword="null"/>
/// when verbose output is off. Never receives a token.
/// </param>
/// <param name="Notice">
/// Receives the renewal notes, which are information lines, or <see langword="null"/> to drop them. Never receives a
/// token.
/// </param>
internal sealed record TokenSourceLog(Action<string>? Verbose, Action<string>? Notice)
{
    /// <summary>A log that drops every line.</summary>
    public static TokenSourceLog None { get; } = new(null, null);
}
