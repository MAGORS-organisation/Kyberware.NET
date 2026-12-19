using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Runs a keyring helper program (<c>security</c>, <c>secret-tool</c>). A credential only ever
/// travels on standard input, never in the arguments, so other users cannot read it from the
/// process list.
/// </summary>
internal static class CredentialProcess
{
    /// <summary>How long a helper may run; the keychain can wait for the user to unlock it.</summary>
    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(2);

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Runs a program to completion.</summary>
    /// <param name="fileName">The full path of the program.</param>
    /// <param name="arguments">The arguments. Never a credential.</param>
    /// <param name="standardInput">Text written to standard input before it is closed, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the run and stops the program.</param>
    /// <returns>The exit code and the output.</returns>
    /// <exception cref="CliException">The program cannot be started or does not finish in time.</exception>
    public static async Task<CredentialProcessResult> RunAsync(
        string fileName,
        string[] arguments,
        string? standardInput,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        ProcessStartInfo startInfo = new(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = s_utf8,
            StandardOutputEncoding = s_utf8,
            StandardErrorEncoding = s_utf8,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        string program = Path.GetFileName(fileName);
        using Process process = new() { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new CliException($"Cannot start {program}.", ExitCodes.ServerError);
            }
        }
        catch (Win32Exception ex)
        {
            throw new CliException($"Cannot start {program}: {ex.Message}", ExitCodes.ServerError, null, ex);
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(s_timeout);
        Task<string>? output = null;
        Task<string>? error = null;
        try
        {
            output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            error = process.StandardError.ReadToEndAsync(timeout.Token);
            await WriteInputAsync(process.StandardInput, standardInput, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return new CredentialProcessResult(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            Stop(process);
            ObserveFault(output);
            ObserveFault(error);
            throw new CliException(
                $"{program} did not finish within two minutes.",
                ExitCodes.ServerError,
                "Unlock the keyring, or " + CredentialStoreFactory.FileStoreAdvice,
                ex);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            ObserveFault(output);
            ObserveFault(error);
            throw;
        }
    }

    private static void ObserveFault(Task? task)
    {
        if (task is not null)
        {
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static async Task WriteInputAsync(StreamWriter input, string? text, CancellationToken cancellationToken)
    {
        try
        {
            if (!string.IsNullOrEmpty(text))
            {
                await input.WriteAsync(text.AsMemory(), cancellationToken);
                await input.FlushAsync(cancellationToken);
            }
        }
        catch (IOException)
        {
            // The program exited before it read its input; its exit code says what went wrong.
        }
        finally
        {
            try
            {
                input.Close();
            }
            catch (IOException)
            {
                // As above: a closed pipe is reported through the exit code.
            }
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // The process has already exited.
        }
        catch (Win32Exception)
        {
            // The process could not be stopped; it ends on its own once its pipes close.
        }
    }
}
