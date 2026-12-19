using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The Ctrl+Z and <c>fg</c> signals of the process: SIGTSTP suspends the panel and then lets the default stop
/// follow, SIGCONT resumes it. On Windows, which has neither signal, the registration does nothing.
/// </summary>
internal sealed class PosixTerminalSignals : ITerminalSignals
{
    /// <inheritdoc/>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The registrations belong to the returned object, which disposes them; they are disposed here when that fails.")]
    public IDisposable Register(Action suspend, Action resume)
    {
        ArgumentNullException.ThrowIfNull(suspend);
        ArgumentNullException.ThrowIfNull(resume);

        if (OperatingSystem.IsWindows())
        {
            return new Registrations(null, null);
        }

        PosixSignalRegistration? stop = null;
        PosixSignalRegistration? cont = null;
        try
        {
            // Cancel stays false, so the default action (the stop) follows once the panel gave the terminal back.
            stop = PosixSignalRegistration.Create(PosixSignal.SIGTSTP, _ => suspend());
            cont = PosixSignalRegistration.Create(PosixSignal.SIGCONT, _ => resume());
            Registrations registrations = new(stop, cont);
            stop = null;
            cont = null;
            return registrations;
        }
        catch (PlatformNotSupportedException)
        {
            return new Registrations(null, null);
        }
        finally
        {
            stop?.Dispose();
            cont?.Dispose();
        }
    }

    /// <summary>The two signal registrations, disposed together.</summary>
    /// <param name="stop">The SIGTSTP registration, or <see langword="null"/>.</param>
    /// <param name="cont">The SIGCONT registration, or <see langword="null"/>.</param>
    private sealed class Registrations(PosixSignalRegistration? stop, PosixSignalRegistration? cont) : IDisposable
    {
        /// <summary>Ends both registrations.</summary>
        public void Dispose()
        {
            stop?.Dispose();
            cont?.Dispose();
        }
    }
}
