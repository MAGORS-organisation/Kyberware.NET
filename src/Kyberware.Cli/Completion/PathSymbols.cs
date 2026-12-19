using System.CommandLine;

namespace Kyberware.Cli.Completion;

/// <summary>
/// Decides which options and arguments take a file path, so completion lets the shell offer file names there and
/// nowhere else.
/// </summary>
/// <remarks>
/// The decision follows the names and help names the commands already use: <c>-o, --file &lt;path|-&gt;</c>,
/// <c>--rules-file &lt;path|-&gt;</c>, <c>--report &lt;path&gt;</c>, <c>--resume &lt;report&gt;</c> and the
/// <c>&lt;file&gt;</c> argument of <c>links import</c>.
/// </remarks>
internal static class PathSymbols
{
    /// <summary>
    /// Whether an option takes a file path: its name is <c>--file</c> or ends with <c>-file</c>, or a
    /// <c>|</c>-separated part of its help name is <c>path</c>, <c>file</c> or <c>report</c>.
    /// </summary>
    /// <param name="option">The option.</param>
    /// <returns><see langword="true"/> for a path.</returns>
    public static bool IsPath(Option option)
    {
        ArgumentNullException.ThrowIfNull(option);

        return string.Equals(option.Name, "--file", StringComparison.Ordinal)
            || option.Name.EndsWith("-file", StringComparison.Ordinal)
            || HasSegment(option.HelpName, "path", "file", "report");
    }

    /// <summary>
    /// Whether an argument takes a file path: its name is <c>file</c> or <c>path</c>, or a <c>|</c>-separated part of
    /// its help name is <c>path</c> or <c>file</c>.
    /// </summary>
    /// <param name="argument">The argument.</param>
    /// <returns><see langword="true"/> for a path.</returns>
    public static bool IsPath(Argument argument)
    {
        ArgumentNullException.ThrowIfNull(argument);

        return argument.Name is "file" or "path" || HasSegment(argument.HelpName, "path", "file");
    }

    /// <summary>Whether an option or an argument takes a file path; any other symbol does not.</summary>
    /// <param name="symbol">The symbol.</param>
    /// <returns><see langword="true"/> for an option or argument that takes a path.</returns>
    public static bool IsPath(Symbol symbol) => symbol switch
    {
        Option option => IsPath(option),
        Argument argument => IsPath(argument),
        _ => false,
    };

    /// <summary>Whether a help name such as <c>path|-</c> has one of the given parts.</summary>
    /// <param name="helpName">The help name, or <see langword="null"/>.</param>
    /// <param name="segments">The parts to look for, compared ordinally.</param>
    /// <returns><see langword="true"/> when one part equals one of them.</returns>
    private static bool HasSegment(string? helpName, params ReadOnlySpan<string> segments)
    {
        if (string.IsNullOrEmpty(helpName))
        {
            return false;
        }

        foreach (string part in helpName.Split('|'))
        {
            foreach (string segment in segments)
            {
                if (string.Equals(part, segment, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
