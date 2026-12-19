namespace Kyberware.Cli.Watch;

/// <summary>
/// Tells the panel when the shell stops and continues the process (Ctrl+Z and <c>fg</c> on Unix), so it can give
/// the terminal back and take it again.
/// </summary>
internal interface ITerminalSignals
{
    /// <summary>Registers the actions until the returned registration is disposed.</summary>
    /// <param name="suspend">Runs when the process is about to stop (SIGTSTP); may run on another thread.</param>
    /// <param name="resume">Runs when the process continues (SIGCONT); may run on another thread.</param>
    /// <returns>The registration.</returns>
    IDisposable Register(Action suspend, Action resume);
}
