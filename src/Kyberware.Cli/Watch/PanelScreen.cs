using System.Globalization;
using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;

using Spectre.Console;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The terminal the panel is drawn on: the escape sequences are written through Spectre.Console.Ansi's
/// <see cref="AnsiWriter"/>, with absolute cursor positions, the alternate screen and one write per frame, so a frame
/// never tears and the screen never scrolls. Colors off write no SGR sequence at all, but keep the cursor movement.
/// </summary>
/// <remarks>
/// <para>
/// On Windows the capabilities of the process's standard output are detected, which also switches the console to
/// virtual terminal processing. Everywhere else, and for any other writer, ANSI is assumed with the alternate screen:
/// outside Windows Spectre would decide only by matching <c>TERM</c> against a fixed list, which refuses capable
/// terminals. The panel is drawn when <c>TERM</c> is not <c>dumb</c> and, outside Windows, set at all
/// (<see cref="CanDraw"/>); the platform is the environment's, never the operating system's, so every case is testable
/// on every system.
/// </para>
/// <para>
/// One lock serializes <see cref="Enter"/>, <see cref="Draw"/>, <see cref="Leave"/>, <see cref="Suspend"/> and
/// <see cref="Resume"/>, because Ctrl+Z and <c>fg</c> arrive on the runtime's signal thread.
/// </para>
/// </remarks>
internal sealed class PanelScreen
{
    /// <summary>The variable that names the terminal type.</summary>
    private const string TermVariable = "TERM";

    /// <summary>Serializes every write.</summary>
    private readonly Lock _gate = new();

    /// <summary>Standard output.</summary>
    private readonly TextWriter _writer;

    /// <summary>What the terminal understands.</summary>
    private readonly AnsiCapabilities _capabilities;

    /// <summary>Whether the screen was entered and not left.</summary>
    private bool _entered;

    /// <summary>Whether the screen is suspended (between Ctrl+Z and <c>fg</c>): nothing is drawn.</summary>
    private bool _suspended;

    /// <summary>The lines of the last frame, under which the prompt continues when there is no alternate screen.</summary>
    private int _lastLines;

    /// <summary>Whether the next frame must be drawn whole.</summary>
    private bool _needsFullFrame;

    /// <summary>Creates the screen.</summary>
    /// <param name="writer">Standard output.</param>
    /// <param name="capabilities">What the terminal understands.</param>
    /// <param name="colors">Whether colors are on.</param>
    /// <param name="canDraw">Whether the panel can be drawn.</param>
    /// <param name="termMissing">Whether <c>TERM</c> is missing outside Windows.</param>
    private PanelScreen(TextWriter writer, AnsiCapabilities capabilities, bool colors, bool canDraw, bool termMissing)
    {
        _writer = writer;
        _capabilities = capabilities;
        Colors = colors;
        CanDraw = canDraw;
        TermMissing = termMissing;
    }

    /// <summary>
    /// Whether the panel can be drawn: <c>TERM</c> is not <c>dumb</c> (ignoring case), and on Windows the console
    /// supports cursor movement, elsewhere <c>TERM</c> is set.
    /// </summary>
    public bool CanDraw { get; }

    /// <summary>Whether the platform is not Windows and <c>TERM</c> is not set, so the terminal type is not known.</summary>
    public bool TermMissing { get; }

    /// <summary>Whether colors are on; with them off every tone is plain and no SGR sequence is written.</summary>
    public bool Colors { get; }

    /// <summary>Whether the next frame must be drawn whole: set by <see cref="Resume"/>, cleared by a full <see cref="Draw"/>.</summary>
    public bool NeedsFullFrame
    {
        get
        {
            lock (_gate)
            {
                return _needsFullFrame;
            }
        }
    }

    /// <summary>Creates the screen over standard output.</summary>
    /// <param name="writer">Standard output.</param>
    /// <param name="colors">Whether colors are on (the console's color system is not <c>NoColors</c>).</param>
    /// <param name="environment">The environment, for the platform and <c>TERM</c>.</param>
    /// <returns>The screen.</returns>
    public static PanelScreen Create(TextWriter writer, bool colors, CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(environment);

        bool windows = environment.Platform == OSPlatform.Windows;
        bool console = ReferenceEquals(writer, Console.Out);
        string? term = environment.Get(TermVariable);
        bool dumb = string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);

        AnsiCapabilities capabilities;
        if (windows && console)
        {
            capabilities = AnsiCapabilities.Create(
                writer,
                new AnsiWriterSettings
                {
                    Ansi = AnsiSupport.Detect,
                    ColorSystem = colors ? ColorSystemSupport.Detect : ColorSystemSupport.NoColors,
                });
        }
        else
        {
            capabilities = AnsiCapabilities.Create(
                writer,
                new AnsiWriterSettings
                {
                    Ansi = AnsiSupport.Yes,
                    ColorSystem = !colors
                        ? ColorSystemSupport.NoColors
                        : console ? ColorSystemSupport.Detect : ColorSystemSupport.Standard,
                });
            capabilities.AlternateBuffer = true;
        }

        bool canDraw = !dumb && (windows ? capabilities.Ansi : term is not null);
        return new PanelScreen(writer, capabilities, colors, canDraw, termMissing: !windows && term is null);
    }

    /// <summary>
    /// Creates a screen over a writer whose capabilities are known, for example a terminal without an alternate screen,
    /// where the prompt continues under the last frame; the panel can be drawn on it.
    /// </summary>
    /// <param name="writer">The writer the frames go to.</param>
    /// <param name="capabilities">What the terminal understands.</param>
    /// <param name="colors">Whether colors are on.</param>
    /// <returns>The screen.</returns>
    internal static PanelScreen Create(TextWriter writer, AnsiCapabilities capabilities, bool colors)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(capabilities);
        return new PanelScreen(writer, capabilities, colors, canDraw: true, termMissing: false);
    }

    /// <summary>Takes the screen: the alternate screen when there is one, the cursor hidden, the screen cleared.</summary>
    public void Enter()
    {
        lock (_gate)
        {
            Write(EnterSequences);
            _entered = true;
            _suspended = false;
        }
    }

    /// <summary>
    /// Draws a frame in one write: every line at its row from the first column, its segments, the rest of the row
    /// erased; the rows below the last line erased. Writes nothing before <see cref="Enter"/> and while suspended.
    /// </summary>
    /// <param name="lines">The lines from the top.</param>
    /// <param name="size">The terminal size.</param>
    /// <param name="full">Whether the screen is cleared first.</param>
    /// <exception cref="IOException">Standard output cannot be written.</exception>
    public void Draw(IReadOnlyList<PanelLine> lines, PanelSize size, bool full)
    {
        ArgumentNullException.ThrowIfNull(lines);

        lock (_gate)
        {
            if (!_entered || _suspended)
            {
                return;
            }

            Write(ansi =>
            {
                if (full)
                {
                    ansi.EraseInDisplay(2);
                }

                for (int i = 0; i < lines.Count; i++)
                {
                    ansi.CursorPosition(i + 1, 1);
                    foreach (PanelSegment segment in lines[i].Segments)
                    {
                        ansi.Write(segment.Text, StyleOf(segment.Tone));
                    }

                    if (Colors)
                    {
                        ansi.ResetStyle();
                    }

                    ansi.EraseInLine(0);
                }

                if (lines.Count < size.Height)
                {
                    ansi.CursorPosition(lines.Count + 1, 1);
                    ansi.EraseInDisplay(0);
                }
            });

            _lastLines = lines.Count;
            if (full)
            {
                _needsFullFrame = false;
            }
        }
    }

    /// <summary>
    /// Gives the screen back: the style reset, the cursor shown, the alternate screen left (else the cursor under the
    /// last frame). Writes nothing when the screen was not entered or is suspended; a failure to write is ignored, as
    /// this runs while the command ends.
    /// </summary>
    public void Leave()
    {
        lock (_gate)
        {
            if (!_entered)
            {
                return;
            }

            bool suspended = _suspended;
            _entered = false;
            _suspended = false;
            if (!suspended)
            {
                TryWrite(LeaveSequences);
            }
        }
    }

    /// <summary>
    /// Ctrl+Z: gives the screen back as <see cref="Leave"/> does, so the shell has its normal screen and cursor while
    /// the process is stopped; no frame is drawn until <see cref="Resume"/>.
    /// </summary>
    public void Suspend()
    {
        lock (_gate)
        {
            if (!_entered || _suspended)
            {
                return;
            }

            _suspended = true;
            TryWrite(LeaveSequences);
        }
    }

    /// <summary><c>fg</c>: takes the screen again after <see cref="Suspend"/>; the next frame is drawn whole in any case.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (_entered && _suspended)
            {
                _suspended = false;
                TryWrite(EnterSequences);
            }

            _needsFullFrame = true;
        }
    }

    /// <summary>The sequences that take the screen.</summary>
    /// <param name="ansi">The writer.</param>
    private void EnterSequences(AnsiWriter ansi)
    {
        if (_capabilities.AlternateBuffer)
        {
            ansi.EnterAltScreen();
        }

        ansi.HideCursor();
        ansi.EraseInDisplay(2);
    }

    /// <summary>The sequences that give the screen back.</summary>
    /// <param name="ansi">The writer.</param>
    private void LeaveSequences(AnsiWriter ansi)
    {
        if (Colors)
        {
            ansi.ResetStyle();
        }

        ansi.ShowCursor();
        if (_capabilities.AlternateBuffer)
        {
            ansi.ExitAltScreen();
        }
        else
        {
            ansi.CursorPosition(_lastLines + 1, 1);
        }
    }

    /// <summary>The style of a tone: plain for every tone while colors are off.</summary>
    /// <param name="tone">The tone.</param>
    /// <returns>The style.</returns>
    private Style StyleOf(PanelTone tone)
    {
        if (!Colors)
        {
            return Style.Plain;
        }

        return tone switch
        {
            PanelTone.Bold => new Style(decoration: Decoration.Bold),
            PanelTone.Dim => new Style(decoration: Decoration.Dim),
            PanelTone.Ok => new Style(foreground: Color.Green),
            PanelTone.Attention => new Style(foreground: Color.Yellow),
            PanelTone.Failed => new Style(foreground: Color.Red),
            PanelTone.Clicks => new Style(foreground: Color.Teal),
            PanelTone.Installs => new Style(foreground: Color.Purple),
            _ => Style.Plain,
        };
    }

    /// <summary>Composes sequences into one text and writes it to standard output in one write, then flushes.</summary>
    /// <param name="compose">Writes the sequences.</param>
    /// <exception cref="IOException">Standard output cannot be written.</exception>
    private void Write(Action<AnsiWriter> compose)
    {
        using StringWriter frame = new(CultureInfo.InvariantCulture);
        compose(new AnsiWriter(frame, _capabilities));
        _writer.Write(frame.ToString());
        _writer.Flush();
    }

    /// <summary>Writes as <see cref="Write"/> does, ignoring a failure of standard output.</summary>
    /// <param name="compose">Writes the sequences.</param>
    private void TryWrite(Action<AnsiWriter> compose)
    {
        try
        {
            Write(compose);
        }
        catch (IOException)
        {
            // The terminal went away while the screen was given back; there is nothing left to restore.
        }
        catch (ObjectDisposedException)
        {
            // As above: standard output was closed.
        }
    }
}
