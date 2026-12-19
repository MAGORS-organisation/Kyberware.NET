namespace Kyberware.Cli.Http;

/// <summary>
/// A failure as the user sees it: an English message, an optional hint and the process exit code.
/// </summary>
/// <param name="Message">
/// What went wrong. The first line is one sentence; further lines carry the server's detail when it
/// adds information and one <c>field: message</c> line per field error.
/// </param>
/// <param name="Hint">What the user can do next, usually naming a command, or <see langword="null"/>.</param>
/// <param name="ExitCode">The process exit code, one of <see cref="ExitCodes"/>.</param>
internal sealed record CliError(string Message, string? Hint, int ExitCode);
