using System.Runtime.InteropServices;
using System.Text;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli;

/// <summary>Process entry point of <c>kyberware</c>.</summary>
internal static class Program
{
    /// <summary>Runs one command line against the real process and returns its exit code.</summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The process exit code, one of <see cref="ExitCodes"/>.</returns>
    /// <remarks>
    /// <para>
    /// On Windows the console's output code page belongs to the console window, which the shell that
    /// started the CLI shares; it is put back on exit, so later programs in that window see the code
    /// page they expect.
    /// </para>
    /// <para>
    /// Ctrl+C and SIGTERM belong to the CLI, not to System.CommandLine (whose handler ends the process
    /// 2 seconds after Ctrl+C, which would leave an external editor without its CLI). Every signal goes
    /// through <see cref="CliServices.Interrupts"/>: while an editor runs it is ignored, the first one
    /// otherwise cancels the command (exit code 130), and a second one ends the process.
    /// </para>
    /// </remarks>
    private static async Task<int> Main(string[] args)
    {
        Encoding? original = OperatingSystem.IsWindows() ? TryGetOutputEncoding() : null;
        UseUtf8Output();
        try
        {
            using HttpClient http = CliServices.CreateHttpClient();
            CliServices services = CliServices.ForProcess(http);
            using CancellationTokenSource cancellation = new();
            InterruptGate interrupts = services.Interrupts;

            ConsoleCancelEventHandler onCancelKeyPress = (_, e) => HandleCancelKeyPress(interrupts, cancellation, e);
            Console.CancelKeyPress += onCancelKeyPress;
            using PosixSignalRegistration? termination = RegisterTermination(interrupts, cancellation);
            try
            {
                return await CliApplication.RunAsync(args, services, cancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                Console.CancelKeyPress -= onCancelKeyPress;
            }
        }
        finally
        {
            if (original is not null)
            {
                RestoreOutputEncoding(original);
            }
        }
    }

    /// <summary>
    /// Handles Ctrl+C (and Ctrl+Break): ignored while an editor runs, the first one cancels the
    /// command, a later one lets the process end.
    /// </summary>
    /// <param name="interrupts">The gate that decides.</param>
    /// <param name="cancellation">Cancels the running command.</param>
    /// <param name="e">The event; <see cref="ConsoleCancelEventArgs.Cancel"/> keeps the process alive.</param>
    private static void HandleCancelKeyPress(InterruptGate interrupts, CancellationTokenSource cancellation, ConsoleCancelEventArgs e)
    {
        switch (interrupts.Signal())
        {
            case InterruptAction.Ignore:
                KeepRunning(e, true);
                break;
            case InterruptAction.Cancel:
                TryCancel(cancellation);
                KeepRunning(e, true);
                break;
            default:
                KeepRunning(e, false);
                break;
        }
    }

    /// <summary>Sets whether the process survives the key press.</summary>
    /// <param name="e">The event.</param>
    /// <param name="keepRunning"><see langword="true"/> to keep the process alive.</param>
    /// <remarks>A platform that cannot cancel Ctrl+Break refuses the setting; the process then ends as it would anyway.</remarks>
    private static void KeepRunning(ConsoleCancelEventArgs e, bool keepRunning)
    {
        try
        {
            e.Cancel = keepRunning;
        }
        catch (InvalidOperationException)
        {
            // Ctrl+Break cannot be cancelled here.
        }
    }

    /// <summary>
    /// Registers the SIGTERM handler: the command is cancelled (also while an editor runs, since the
    /// whole session is ending), and a signal after the cancellation lets the process end.
    /// </summary>
    /// <param name="interrupts">The gate that decides.</param>
    /// <param name="cancellation">Cancels the running command.</param>
    /// <returns>The registration, or <see langword="null"/> where the platform has no such signal.</returns>
    private static PosixSignalRegistration? RegisterTermination(InterruptGate interrupts, CancellationTokenSource cancellation)
    {
        try
        {
            return PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                if (interrupts.SignalTermination() == InterruptAction.Terminate)
                {
                    context.Cancel = false;
                    return;
                }

                TryCancel(cancellation);
                context.Cancel = true;
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Cancels the command, unless the process is already past it.</summary>
    /// <param name="cancellation">The cancellation source of the command.</param>
    private static void TryCancel(CancellationTokenSource cancellation)
    {
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The command already finished; nothing is left to cancel.
        }
    }

    /// <summary>
    /// Writes standard output and standard error as UTF-8 without a byte order mark, so the status
    /// symbols (✓ ! ✗ ·) survive on every console. Runs before anything reads
    /// <see cref="Console.Out"/>, because setting the encoding replaces the writers.
    /// </summary>
    private static void UseUtf8Output()
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (IOException)
        {
            // No console to configure (for example a detached process); the default encoding stays.
        }
    }

    /// <summary>Reads the console's output encoding.</summary>
    /// <returns>The encoding, or <see langword="null"/> when there is no console to ask.</returns>
    private static Encoding? TryGetOutputEncoding()
    {
        try
        {
            return Console.OutputEncoding;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Puts the console's output encoding back to what it was before the CLI ran.</summary>
    /// <param name="encoding">The encoding to restore.</param>
    private static void RestoreOutputEncoding(Encoding encoding)
    {
        try
        {
            Console.OutputEncoding = encoding;
        }
        catch (IOException)
        {
            // The console went away; there is nothing left to restore.
        }
    }
}
