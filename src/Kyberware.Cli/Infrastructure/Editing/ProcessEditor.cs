using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Kyberware.Cli.Infrastructure.Editing;

/// <summary>
/// Runs the user's editor (<see cref="EditorCommandLine.Resolve"/>) as a child process that inherits
/// the terminal, and waits for it to exit.
/// </summary>
/// <remarks>
/// <para>
/// The program is found through <see cref="EditorCommandLine.ResolveProgram"/>, so it never comes from
/// the current directory. It is started with its full path, the configured arguments and the file
/// path, without a shell and without redirected streams.
/// </para>
/// <para>
/// A Windows batch file (<c>.cmd</c> or <c>.bat</c>, as <c>code</c> and <c>subl</c> are) runs through
/// <c>cmd.exe /d /s /c ""&lt;program&gt;" &lt;arguments&gt; "&lt;file&gt;""</c> with the raw argument
/// string, because the quoting of <see cref="ProcessStartInfo.ArgumentList"/> breaks <c>cmd /s /c</c>.
/// A file path holding <c>"</c> or <c>%</c> is refused there, since <c>cmd</c> expands <c>%</c> even
/// inside quotes.
/// </para>
/// <para>
/// The wait for the editor is never cancelled: Ctrl+C while it runs belongs to the editor (vi and
/// nano use the key), and the CLI keeps waiting, as git does.
/// </para>
/// </remarks>
internal sealed class ProcessEditor : IExternalEditor
{
    /// <summary>The hint of every start failure.</summary>
    private const string StartHint = "Set KYBERWARE_EDITOR, VISUAL or EDITOR to an editor command, for example \"code --wait\".";

    /// <summary>The environment whose variables and platform apply.</summary>
    private readonly CliEnvironment _environment;

    /// <summary>Creates the editor of an environment.</summary>
    /// <param name="environment">The environment; its editor variables, <c>PATH</c> and platform apply.</param>
    public ProcessEditor(CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _environment = environment;
        DisplayName = EditorCommandLine.Resolve(environment);
    }

    /// <inheritdoc/>
    public string DisplayName { get; }

    /// <inheritdoc/>
    public async Task<EditorRun> EditAsync(string filePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        bool windows = _environment.Platform == OSPlatform.Windows;
        IReadOnlyList<string> tokens = EditorCommandLine.Split(DisplayName, windows, File.Exists);
        if (tokens.Count == 0)
        {
            throw StartFailure("the command is empty");
        }

        string program = EditorCommandLine.ResolveProgram(tokens[0], _environment, File.Exists)
            ?? throw StartFailure(tokens[0] + " was not found in the directories of PATH");

        ProcessStartInfo start = new()
        {
            UseShellExecute = false,
        };

        if (windows && IsBatchFile(program))
        {
            if (HasUnsafeBatchCharacters(program))
            {
                throw StartFailure("the path of the editor batch file holds characters that cmd.exe cannot pass safely");
            }

            for (int i = 1; i < tokens.Count; i++)
            {
                if (HasUnsafeBatchCharacters(tokens[i]))
                {
                    throw StartFailure("an editor argument holds characters that cmd.exe cannot pass safely");
                }
            }

            if (HasUnsafeBatchCharacters(filePath))
            {
                throw StartFailure("the path of the file to edit holds characters that cmd.exe cannot pass safely");
            }

            start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            start.Arguments = BatchArguments(program, tokens, filePath);
        }
        else
        {
            start.FileName = program;
            for (int i = 1; i < tokens.Count; i++)
            {
                start.ArgumentList.Add(tokens[i]);
            }

            start.ArgumentList.Add(filePath);
        }

        using Process process = new() { StartInfo = start };
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (!process.Start())
            {
                throw StartFailure("no process was started");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            throw StartFailure(ex.Message.Trim().TrimEnd('.'), ex);
        }

        // Ctrl+C while the editor runs is suppressed by InterruptGate, so this token is only
        // cancelled on SIGTERM (session termination) or direct caller cancellation.
        await process.WaitForExitAsync(cancellationToken);
        return new EditorRun(process.ExitCode, Stopwatch.GetElapsedTime(started));
    }

    private static readonly System.Buffers.SearchValues<char> UnsafeBatchCharacters =
        System.Buffers.SearchValues.Create("\"%&|<>^\r\n");

    /// <summary>Whether a token contains characters that <c>cmd.exe /d /s /c</c> interprets or breaks quoting on.</summary>
    private static bool HasUnsafeBatchCharacters(string value) =>
        value.AsSpan().IndexOfAny(UnsafeBatchCharacters) >= 0;

    /// <summary>Whether a program is a Windows batch file, which only <c>cmd.exe</c> can run.</summary>
    /// <param name="program">The program path.</param>
    /// <returns><see langword="true"/> for <c>.cmd</c> and <c>.bat</c>.</returns>
    private static bool IsBatchFile(string program) =>
        program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The raw argument string of <c>cmd.exe</c> for a batch file:
    /// <c>/d /s /c ""&lt;program&gt;" &lt;arguments&gt; "&lt;file&gt;""</c>. With <c>/s</c>, cmd removes
    /// the outer pair of quotes and runs the rest as it is.
    /// </summary>
    /// <param name="program">The full path of the batch file.</param>
    /// <param name="tokens">The command line; the tokens after the first are the arguments.</param>
    /// <param name="filePath">The file to edit.</param>
    /// <returns>The argument string.</returns>
    private static string BatchArguments(string program, IReadOnlyList<string> tokens, string filePath)
    {
        StringBuilder command = new();
        command.Append("/d /s /c \"\"").Append(program).Append('"');
        for (int i = 1; i < tokens.Count; i++)
        {
            string argument = tokens[i];
            command.Append(' ');
            if (argument.Length == 0 || argument.Any(char.IsWhiteSpace))
            {
                command.Append('"').Append(argument).Append('"');
            }
            else
            {
                command.Append(argument);
            }
        }

        command.Append(" \"").Append(filePath).Append("\"\"");
        return command.ToString();
    }

    /// <summary>The failure for an editor that could not be started.</summary>
    /// <param name="reason">Why, as a phrase without a final period.</param>
    /// <param name="cause">The underlying failure, or <see langword="null"/>.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private CliException StartFailure(string reason, Exception? cause = null) =>
        new("The editor \"" + DisplayName + "\" could not be started: " + reason + ".", ExitCodes.Usage, StartHint, cause);
}
