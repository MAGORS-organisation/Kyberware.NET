using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli;

/// <summary>
/// A failure the command reports to the user as one English sentence, with an optional hint and
/// the process exit code from <see cref="ExitCodes"/>.
/// </summary>
/// <remarks>
/// The message is shown to the user as it is, so it never carries a credential, an API key or a
/// header value.
/// </remarks>
internal sealed class CliException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The sentence shown to the user.</param>
    /// <param name="exitCode">The process exit code, one of <see cref="ExitCodes"/>.</param>
    /// <param name="hint">What the user can do next, usually naming a command, or <see langword="null"/>.</param>
    public CliException(string message, int exitCode, string? hint = null)
        : base(message)
    {
        ExitCode = exitCode;
        Hint = hint;
    }

    /// <summary>Creates the exception with the cause attached.</summary>
    /// <param name="message">The sentence shown to the user.</param>
    /// <param name="exitCode">The process exit code, one of <see cref="ExitCodes"/>.</param>
    /// <param name="hint">What the user can do next, usually naming a command, or <see langword="null"/>.</param>
    /// <param name="innerException">The cause.</param>
    public CliException(string message, int exitCode, string? hint, Exception? innerException)
        : base(message, innerException)
    {
        ExitCode = exitCode;
        Hint = hint;
    }

    /// <summary>Creates the exception for a server or network failure.</summary>
    public CliException()
        : this("The command failed.", ExitCodes.ServerError)
    {
    }

    /// <summary>Creates the exception for a server or network failure.</summary>
    /// <param name="message">The sentence shown to the user.</param>
    public CliException(string message)
        : this(message, ExitCodes.ServerError)
    {
    }

    /// <summary>Creates the exception for a server or network failure with the cause attached.</summary>
    /// <param name="message">The sentence shown to the user.</param>
    /// <param name="innerException">The cause.</param>
    public CliException(string message, Exception innerException)
        : this(message, ExitCodes.ServerError, null, innerException)
    {
    }

    /// <summary>The process exit code, one of <see cref="ExitCodes"/>.</summary>
    public int ExitCode { get; }

    /// <summary>What the user can do next, or <see langword="null"/>.</summary>
    public string? Hint { get; }

    /// <summary>
    /// Whether the server, or a proxy in front of it, answered with a redirect (3xx) that the CLI did
    /// not follow. The request then never reached the endpoint, so nothing it asked for was done.
    /// </summary>
    public bool IsRedirect { get; init; }

    /// <summary>
    /// What the refused action needs, for a refusal built by <see cref="AccessDenied"/>; <see langword="null"/> for
    /// every other failure. <see cref="CommandRunner"/> words a refusal in a token session from it.
    /// </summary>
    public AccessRequirement? Access { get; init; }

    /// <summary>
    /// Whether the failure ended a call of <see cref="Http.KyberwareApiClient"/> before any attempt of it could have
    /// been processed: the sign-in failed before the first request was sent, every request sent was answered 401 or
    /// 429, or a server that is too old refused it (<see cref="IsServerTooOld"/>). A command that would otherwise say
    /// "it may have been created" then knows that nothing was.
    /// </summary>
    /// <remarks>
    /// Set by the client on the exception the token source threw, which it then rethrows as the same instance.
    /// </remarks>
    public bool RequestNotSent { get; set; }

    /// <summary>
    /// Whether the server has the management API from before this CLI client. No command can work with such a server, so
    /// a read that a command can do without still ends the command, and <c>kyberware watch</c> does not connect again.
    /// </summary>
    public bool IsServerTooOld { get; init; }
}
