using Kyberware.Cli.Watch;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// Ctrl+Z and <c>fg</c> for the panel tests: <see cref="Suspend"/> and <see cref="Resume"/> call the actions the panel
/// registered, as SIGTSTP and SIGCONT would. Counts the registrations and how many were disposed, and writes what
/// happens to an optional log, so a test can check the order against the writes of the screen.
/// </summary>
internal sealed class ManualTerminalSignals : ITerminalSignals
{
    /// <summary>Guards the state.</summary>
    private readonly Lock _gate = new();

    /// <summary>Receives <c>register</c> and <c>dispose</c>, or <see langword="null"/>.</summary>
    private readonly Action<string>? _log;

    /// <summary>The registered suspend action, or <see langword="null"/>.</summary>
    private Action? _suspend;

    /// <summary>The registered resume action, or <see langword="null"/>.</summary>
    private Action? _resume;

    /// <summary>Creates the signals.</summary>
    /// <param name="log">Receives <c>register</c> and <c>dispose</c>, or <see langword="null"/>.</param>
    public ManualTerminalSignals(Action<string>? log = null)
    {
        _log = log;
    }

    /// <summary>How many registrations were made.</summary>
    public int Registrations { get; private set; }

    /// <summary>How many registrations were disposed.</summary>
    public int Disposed { get; private set; }

    /// <summary>Whether a registration is in effect.</summary>
    public bool IsRegistered
    {
        get
        {
            lock (_gate)
            {
                return _suspend is not null;
            }
        }
    }

    /// <inheritdoc/>
    public IDisposable Register(Action suspend, Action resume)
    {
        ArgumentNullException.ThrowIfNull(suspend);
        ArgumentNullException.ThrowIfNull(resume);

        lock (_gate)
        {
            Registrations++;
            _suspend = suspend;
            _resume = resume;
        }

        _log?.Invoke("register");
        return new Registration(this);
    }

    /// <summary>Ctrl+Z: calls the registered suspend action, if any.</summary>
    public void Suspend()
    {
        Action? suspend;
        lock (_gate)
        {
            suspend = _suspend;
        }

        suspend?.Invoke();
    }

    /// <summary><c>fg</c>: calls the registered resume action, if any.</summary>
    public void Resume()
    {
        Action? resume;
        lock (_gate)
        {
            resume = _resume;
        }

        resume?.Invoke();
    }

    /// <summary>Ends the registration.</summary>
    private void Unregister()
    {
        lock (_gate)
        {
            Disposed++;
            _suspend = null;
            _resume = null;
        }

        _log?.Invoke("dispose");
    }

    /// <summary>One registration.</summary>
    /// <param name="owner">The signals.</param>
    private sealed class Registration(ManualTerminalSignals owner) : IDisposable
    {
        /// <summary>Whether it was disposed.</summary>
        private bool _disposed;

        /// <summary>Ends the registration; a second call does nothing.</summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                owner.Unregister();
            }
        }
    }
}
