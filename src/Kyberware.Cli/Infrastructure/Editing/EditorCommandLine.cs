using System.Runtime.InteropServices;
using System.Text;

namespace Kyberware.Cli.Infrastructure.Editing;

/// <summary>
/// Which editor command the CLI runs and how its command line is read: <c>KYBERWARE_EDITOR</c>, then
/// <c>VISUAL</c>, then <c>EDITOR</c> (a blank value counts as unset), else <c>notepad.exe</c> on
/// Windows and <c>vi</c> elsewhere.
/// </summary>
/// <remarks>
/// The program is looked up in the <c>PATH</c> of the CLI's environment only, never in the current
/// directory or the CLI's own directory, which <see cref="System.Diagnostics.Process.Start(System.Diagnostics.ProcessStartInfo)"/>
/// would search for a bare name: a file planted in the directory the user works in must not run.
/// </remarks>
internal static class EditorCommandLine
{
    /// <summary>The variable that names the editor for Kyberware alone.</summary>
    public const string EditorVariable = "KYBERWARE_EDITOR";

    /// <summary>The default editor on Windows.</summary>
    public const string WindowsDefault = "notepad.exe";

    /// <summary>The default editor on macOS and Linux.</summary>
    public const string UnixDefault = "vi";

    /// <summary>The program extensions Windows tries when <c>PATHEXT</c> is not set.</summary>
    private const string DefaultPathExtensions = ".COM;.EXE;.BAT;.CMD";

    /// <summary>The variables that name an editor, in order of precedence.</summary>
    private static readonly string[] Variables = [EditorVariable, "VISUAL", "EDITOR"];

    /// <summary>The editor command of an environment.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The command line as configured, trimmed, or the platform's default.</returns>
    public static string Resolve(CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        foreach (string variable in Variables)
        {
            string? value = environment.Get(variable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return environment.Platform == OSPlatform.Windows ? WindowsDefault : UnixDefault;
    }

    /// <summary>
    /// Splits an editor command line into the program and its arguments. On Windows a value that as a
    /// whole names an existing file (an unquoted <c>C:\Program Files\Notepad++\notepad++.exe</c>) is the
    /// program with no arguments. Otherwise whitespace separates, double and single quotes group, and a
    /// backslash escapes the next character only outside Windows, where it is a path separator.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="windows">Whether the Windows rules apply.</param>
    /// <param name="fileExists">Tells whether a file exists.</param>
    /// <returns>The program and its arguments; empty for a blank command line.</returns>
    public static IReadOnlyList<string> Split(string commandLine, bool windows, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        ArgumentNullException.ThrowIfNull(fileExists);

        string trimmed = commandLine.Trim();
        if (trimmed.Length == 0)
        {
            return [];
        }

        if (windows && fileExists(trimmed))
        {
            return [trimmed];
        }

        List<string> tokens = [];
        StringBuilder current = new();
        bool inToken = false;
        char quote = '\0';
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else if (!windows && quote == '"' && c == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] is '"' or '\\' or '$' or '`')
                {
                    current.Append(trimmed[++i]);
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }

                continue;
            }

            inToken = true;
            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (!windows && c == '\\' && i + 1 < trimmed.Length)
            {
                current.Append(trimmed[++i]);
            }
            else
            {
                current.Append(c);
            }
        }

        if (inToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    /// <summary>
    /// Finds the program of an editor command: a rooted path as it is, a path with a directory part made
    /// absolute, and a bare name in the <c>PATH</c> directories of the environment only (on Windows
    /// with every <c>PATHEXT</c> extension, or as given when it already ends in one).
    /// </summary>
    /// <param name="token">The first token of the command line.</param>
    /// <param name="environment">The environment whose <c>PATH</c>, <c>PATHEXT</c> and platform apply.</param>
    /// <param name="fileExists">Tells whether a file exists.</param>
    /// <returns>The full path of the program, or <see langword="null"/> when a bare name is not found.</returns>
    public static string? ResolveProgram(string token, CliEnvironment environment, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(fileExists);

        if (token.Length == 0)
        {
            return null;
        }

        bool windows = environment.Platform == OSPlatform.Windows;
        if (Path.IsPathRooted(token))
        {
            return token;
        }

        if (token.Contains('/', StringComparison.Ordinal) || (windows && token.Contains('\\', StringComparison.Ordinal)))
        {
            return Path.GetFullPath(token);
        }

        string[] extensions = windows ? PathExtensions(environment) : [];
        bool hasExtension = windows && extensions.Any(extension => token.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        foreach (string directory in PathDirectories(environment))
        {
            if (!windows || hasExtension)
            {
                string candidate = Path.Combine(directory, token);
                if (fileExists(candidate))
                {
                    return candidate;
                }

                continue;
            }

            foreach (string extension in extensions)
            {
                string candidate = Path.Combine(directory, token + extension);
                if (fileExists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The directories of <c>PATH</c> in order, without blanks, surrounding quotes and relative entries
    /// (an empty entry or <c>.</c> would mean the current directory).
    /// </summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The directories.</returns>
    private static IEnumerable<string> PathDirectories(CliEnvironment environment)
    {
        string? path = environment.Get("PATH");
        if (string.IsNullOrEmpty(path))
        {
            yield break;
        }

        foreach (string entry in path.Split(Path.PathSeparator))
        {
            string directory = entry.Trim().Trim('"');
            if (directory.Length > 0 && Path.IsPathFullyQualified(directory))
            {
                yield return directory;
            }
        }
    }

    /// <summary>The program extensions of <c>PATHEXT</c>, each with its leading dot.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The extensions in order.</returns>
    private static string[] PathExtensions(CliEnvironment environment)
    {
        string value = environment.Get("PATHEXT") ?? DefaultPathExtensions;
        return value
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(extension => extension.StartsWith('.'))
            .ToArray();
    }
}
