using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Output;

/// <summary>
/// Decides whether a stream gets colors and text styles (ANSI escape sequences).
/// </summary>
/// <remarks>
/// Colors are off when any of these holds: the <c>NO_COLOR</c> environment variable has a non-empty
/// value (<see href="https://no-color.org"/>), <c>--no-color</c> was given, the stream is redirected
/// to a file or a pipe, or <c>TERM</c> is <c>dumb</c>. Without colors Spectre.Console writes no escape
/// sequence at all, and the status symbols still carry the meaning.
/// </remarks>
internal static class ColorPolicy
{
    /// <summary>The environment variable that names the terminal type.</summary>
    public const string TerminalVariable = "TERM";

    /// <summary>Decides whether a stream gets colors.</summary>
    /// <param name="env">The process environment.</param>
    /// <param name="noColorFlag"><see langword="true"/> when <c>--no-color</c> was given.</param>
    /// <param name="redirected"><see langword="true"/> when the stream is not a terminal.</param>
    /// <returns><see langword="true"/> when colors and styles may be written.</returns>
    public static bool UseColors(CliEnvironment env, bool noColorFlag, bool redirected)
    {
        ArgumentNullException.ThrowIfNull(env);

        if (noColorFlag || redirected)
        {
            return false;
        }

        // CliEnvironment.Get treats an empty value as unset, which is what NO_COLOR asks for.
        if (env.Get(CliEnvironment.NoColorVariable) is not null)
        {
            return false;
        }

        return !string.Equals(env.Get(TerminalVariable), "dumb", StringComparison.Ordinal);
    }
}
