using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The panel of <c>kyberware watch</c>: takes the screen at <see cref="Start"/>, draws a frame whenever the state
/// changed, and gives the screen back at <see cref="Stop"/>.
/// </summary>
/// <remarks>
/// A frame is drawn whole when the terminal size changed since the last frame, when the screen asks for it (after
/// <c>fg</c>, even when nothing changed) or when <see cref="WatchSession.RepaintPeriod"/> passed since the last whole
/// frame, which heals stray output. While paused the frozen view is drawn again only for those reasons. A failure to
/// write ends the command with E9.
/// </remarks>
internal sealed class PanelSink : IWatchSink
{
    /// <summary>The terminal.</summary>
    private readonly PanelScreen _screen;

    /// <summary>The console over standard output, for the terminal size.</summary>
    private readonly IAnsiConsole _stdout;

    /// <summary>The local time zone.</summary>
    private readonly TimeZoneInfo _zone;

    /// <summary>The session's clock.</summary>
    private readonly TimeProvider _clock;

    /// <summary>The Ctrl+Z and <c>fg</c> signals.</summary>
    private readonly ITerminalSignals _signals;

    /// <summary>The characters of the sparklines.</summary>
    private readonly ChartGlyphs _glyphs;

    /// <summary>The registration of the signals while the screen is taken, or <see langword="null"/>.</summary>
    private IDisposable? _registration;

    /// <summary>The version of the state the last frame showed, or <see langword="null"/> before the first frame.</summary>
    private long? _lastVersion;

    /// <summary>Whether the last frame showed the panel paused.</summary>
    private bool _lastPaused;

    /// <summary>The terminal size of the last frame, or <see langword="null"/> before the first frame.</summary>
    private PanelSize? _lastSize;

    /// <summary>When the last whole frame was drawn.</summary>
    private DateTimeOffset _lastFullAt;

    /// <summary>Creates the sink.</summary>
    /// <param name="screen">The terminal.</param>
    /// <param name="stdout">The console over standard output, for the terminal size.</param>
    /// <param name="zone">The local time zone.</param>
    /// <param name="clock">The session's clock.</param>
    /// <param name="signals">The Ctrl+Z and <c>fg</c> signals.</param>
    /// <param name="glyphs">The characters of the sparklines (<see cref="Infrastructure.CliContext.Charts"/>).</param>
    public PanelSink(
        PanelScreen screen,
        IAnsiConsole stdout,
        TimeZoneInfo zone,
        TimeProvider clock,
        ITerminalSignals signals,
        ChartGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(signals);
        ArgumentNullException.ThrowIfNull(glyphs);

        _screen = screen;
        _stdout = stdout;
        _zone = zone;
        _clock = clock;
        _signals = signals;
        _glyphs = glyphs;
    }

    /// <summary>Takes the screen, then registers Ctrl+Z and <c>fg</c>.</summary>
    /// <exception cref="CliException">The terminal cannot be written (E9).</exception>
    public void Start()
    {
        try
        {
            _screen.Enter();
        }
        catch (IOException ex)
        {
            throw TerminalWriteFailed(ex);
        }

        _lastFullAt = _clock.GetUtcNow();
        _registration = _signals.Register(_screen.Suspend, _screen.Resume);
    }

    /// <inheritdoc/>
    public void Record(WatchRecord record)
    {
    }

    /// <inheritdoc/>
    public void Report(WatchNotice notice)
    {
    }

    /// <summary>Draws a frame when the state changed, the size changed, the screen asks for one or a repaint is due.</summary>
    /// <param name="state">The state of the session.</param>
    /// <param name="settings">The settings of the session.</param>
    /// <param name="now">The current instant.</param>
    /// <exception cref="CliException">The terminal cannot be written (E9).</exception>
    public void Refresh(WatchState state, WatchSettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(settings);

        PanelSize size = PanelSize.Of(_stdout);
        bool resized = _lastSize != size;
        bool full = resized || _screen.NeedsFullFrame || now - _lastFullAt >= WatchSession.RepaintPeriod;
        bool changed = state.Paused ? !_lastPaused : state.Version != _lastVersion || _lastPaused;
        if (!full && !changed)
        {
            return;
        }

        WatchView view = WatchViewBuilder.Build(state, settings, now, _zone);
        try
        {
            _screen.Draw(WatchPanel.Render(view, size, _glyphs), size, full);
        }
        catch (IOException ex)
        {
            throw TerminalWriteFailed(ex);
        }

        _lastVersion = state.Version;
        _lastPaused = state.Paused;
        _lastSize = size;
        if (full)
        {
            _lastFullAt = now;
        }
    }

    /// <summary>Ends the registration of the signals, then gives the screen back.</summary>
    public void Stop()
    {
        _registration?.Dispose();
        _registration = null;
        _screen.Leave();
    }

    /// <summary>E9: the panel cannot be written.</summary>
    /// <param name="cause">The failure.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.ServerError"/>.</returns>
    private static CliException TerminalWriteFailed(IOException cause) =>
        new(WatchTexts.TerminalWriteFailed(cause), ExitCodes.ServerError, WatchTexts.TerminalWriteFailedHint, cause);
}
