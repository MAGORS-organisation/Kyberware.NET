using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Kyberware.Cli.Tests.Completion;

/// <summary>The outcome of one shell or program run by the shell smoke tests.</summary>
/// <param name="ExitCode">The exit code.</param>
/// <param name="Stdout">Everything written to standard output.</param>
/// <param name="Stderr">Everything written to standard error.</param>
internal sealed record ShellRun(int ExitCode, string Stdout, string Stderr)
{
    /// <summary>
    /// The longest one process may run: a guard against a shell that hangs, with room for a cold start of Windows
    /// PowerShell and its several completions through the apphost on a slow runner.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>Standard output as lines, without carriage returns and without the empty piece after the last line.</summary>
    public string[] Lines
    {
        get
        {
            string[] lines = Stdout.ReplaceLineEndings("\n").Split('\n');
            return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
        }
    }

    /// <summary>
    /// Runs a program with an empty standard input and waits at most <see cref="Timeout"/>; a program that takes longer
    /// is killed and fails the test.
    /// </summary>
    public static async Task<ShellRun> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string?> environment)
    {
        UTF8Encoding utf8 = new(encoderShouldEmitUTF8Identifier: false);
        ProcessStartInfo start = new(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (KeyValuePair<string, string?> variable in environment)
        {
            if (variable.Value is null)
            {
                start.Environment.Remove(variable.Key);
            }
            else
            {
                start.Environment[variable.Key] = variable.Value;
            }
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException(fileName + " did not start.");
        process.StandardInput.Close();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return new ShellRun(process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            string seconds = Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture);
            Assert.Fail(fileName + " " + string.Join(' ', arguments) + " did not finish within " + seconds + " seconds.");
            throw;
        }
    }

    /// <summary>Ends a process and everything it started; a process that already ended is left alone.</summary>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process ended meanwhile.
        }
        catch (Win32Exception)
        {
            // The process could not be ended; the test fails anyway.
        }
    }
}
