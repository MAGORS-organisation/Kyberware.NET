namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Decides what a Ctrl+C (or a termination signal) does. While an external editor runs, the key
/// belongs to the editor (vi and nano use it), so the CLI keeps waiting, as git does; otherwise the
/// first signal cancels the command and a second one lets the process end.
/// </summary>
/// <remarks>
/// <c>Program.Main</c> owns the signal handlers and asks <see cref="Signal"/> what to do;
/// a command holds <see cref="Suppress"/> around the editor run. The gate is thread-safe: signals
/// arrive on a thread of their own.
/// </remarks>
internal sealed class InterruptGate
{
    /// <summary>Guards the fields below.</summary>
    private readonly Lock _sync = new();

    /// <summary>How many suppressions are held.</summary>
    private int _held;

    /// <summary>Whether a signal already cancelled the command.</summary>
    private bool _cancelled;

    /// <summary>Whether a signal arrived while the latest suppression was held.</summary>
    private bool _interruptedWhileSuppressed;

    /// <summary>
    /// Whether a signal arrived, and was ignored, since the latest call of <see cref="Suppress"/>.
    /// </summary>
    public bool InterruptedWhileSuppressed
    {
        get
        {
            lock (_sync)
            {
                return _interruptedWhileSuppressed;
            }
        }
    }

    /// <summary>
    /// Ignores signals until the returned object is disposed, and resets
    /// <see cref="InterruptedWhileSuppressed"/>. Suppressions nest.
    /// </summary>
    /// <returns>The suppression; dispose it when the editor has exited.</returns>
    public IDisposable Suppress()
    {
        lock (_sync)
        {
            _held++;
            _interruptedWhileSuppressed = false;
        }

        return new InterruptSuppression(this);
    }

    /// <summary>Records one signal and says what to do with it.</summary>
    /// <returns>
    /// <see cref="InterruptAction.Ignore"/> while a suppression is held; otherwise
    /// <see cref="InterruptAction.Cancel"/> for the first signal and <see cref="InterruptAction.Terminate"/>
    /// for every later one.
    /// </returns>
    public InterruptAction Signal()
    {
        lock (_sync)
        {
            if (_held > 0)
            {
                _interruptedWhileSuppressed = true;
                return InterruptAction.Ignore;
            }

            if (!_cancelled)
            {
                _cancelled = true;
                return InterruptAction.Cancel;
            }

            return InterruptAction.Terminate;
        }
    }

    /// <summary>Records a termination signal (SIGTERM), cancelling even while suppressed and terminating on a repeat.</summary>
    /// <returns>
    /// <see cref="InterruptAction.Cancel"/> for the first signal and <see cref="InterruptAction.Terminate"/>
    /// for every later one.
    /// </returns>
    public InterruptAction SignalTermination()
    {
        lock (_sync)
        {
            if (!_cancelled)
            {
                _cancelled = true;
                return InterruptAction.Cancel;
            }

            return InterruptAction.Terminate;
        }
    }

    /// <summary>Ends one suppression; called by <see cref="InterruptSuppression"/>.</summary>
    internal void Release()
    {
        lock (_sync)
        {
            if (_held > 0)
            {
                _held--;
            }
        }
    }
}
