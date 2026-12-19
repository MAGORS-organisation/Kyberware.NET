using Kyberware.Cli.Infrastructure;

using Spectre.Console;

namespace Kyberware.Cli.Output;

/// <summary>
/// The progress line of a download on standard error: <c>Downloading 12.4 MB</c>, rewritten in place.
/// </summary>
/// <remarks>
/// <para>
/// Every frame is written straight to the console's underlying writer as <c>\r</c> and the text,
/// padded with spaces to the length of the frame before, so it works with colors off and with
/// <c>TERM=dumb</c>: no escape sequence and no Spectre markup is ever written. The text is cut to one
/// character less than the console width, because the Windows console never wraps a line that fits
/// but jumps to the next one when the last column is written.
/// </para>
/// <para>
/// At most one frame is written per 250 ms of the clock. <see cref="Show(string)"/> replaces the line
/// at once, for example while a finished download is checked, and the reports after it are ignored.
/// <see cref="Dispose"/> clears the line when a frame was written, so the next line starts clean.
/// When the progress is not shown (standard error is not a terminal), nothing is ever written.
/// </para>
/// </remarks>
internal sealed class DownloadProgress : IProgress<long>, IDisposable
{
    /// <summary>The shortest time between two frames.</summary>
    public static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Serializes the frames of reports from other threads.</summary>
    private readonly Lock _gate = new();

    /// <summary>The console over standard error.</summary>
    private readonly IAnsiConsole _stderr;

    /// <summary>Whether frames are written at all.</summary>
    private readonly bool _show;

    /// <summary>The clock of the frame limit.</summary>
    private readonly TimeProvider _clock;

    /// <summary>The length of the frame written last; 0 before the first.</summary>
    private int _lastLength;

    /// <summary>When the last frame was written, or <see langword="null"/> before the first.</summary>
    private DateTimeOffset? _lastFrame;

    /// <summary>Whether <see cref="Show(string)"/> took the line over.</summary>
    private bool _fixed;

    /// <summary>Whether <see cref="Dispose"/> ran.</summary>
    private bool _disposed;

    /// <summary>Creates the progress line.</summary>
    /// <param name="stderr">The console over standard error.</param>
    /// <param name="show">Whether to write frames: only when standard error is a terminal.</param>
    /// <param name="clock">The clock of the frame limit.</param>
    public DownloadProgress(IAnsiConsole stderr, bool show, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(clock);
        _stderr = stderr;
        _show = show;
        _clock = clock;
    }

    /// <summary>Shows how many bytes arrived: <c>Downloading &lt;size&gt;</c>, at most one frame per 250 ms.</summary>
    /// <param name="value">The bytes so far.</param>
    public void Report(long value)
    {
        if (!_show)
        {
            return;
        }

        lock (_gate)
        {
            if (_fixed || _disposed)
            {
                return;
            }

            DateTimeOffset now = _clock.GetUtcNow();
            if (_lastFrame is DateTimeOffset last && now - last < FrameInterval)
            {
                return;
            }

            _lastFrame = now;
            WriteFrame("Downloading " + DisplayFormat.Bytes(Math.Max(value, 0)));
        }
    }

    /// <summary>Replaces the line at once with a text of its own; later reports are ignored.</summary>
    /// <param name="text">The text, for example <c>Checking the archive</c>; sanitized before it is written.</param>
    public void Show(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!_show)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _fixed = true;
            _lastFrame = _clock.GetUtcNow();
            WriteFrame(TerminalText.Sanitize(text));
        }
    }

    /// <summary>Clears the line when a frame was written: <c>\r</c>, spaces over the last frame, <c>\r</c>.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_show && _lastLength > 0)
            {
                TextWriter writer = _stderr.Profile.Out.Writer;
                writer.Write("\r" + new string(' ', _lastLength) + "\r");
                writer.Flush();
            }
        }
    }

    /// <summary>Writes one frame: <c>\r</c> and the text, cut to the width and padded over the frame before.</summary>
    /// <param name="text">The plain text.</param>
    private void WriteFrame(string text)
    {
        int room = Math.Max(_stderr.Profile.Width - 1, 1);
        string line = text.Length > room ? text[..room] : text;
        string padded = line.Length < _lastLength ? line.PadRight(_lastLength) : line;
        _lastLength = line.Length;

        TextWriter writer = _stderr.Profile.Out.Writer;
        writer.Write("\r" + padded);
        writer.Flush();
    }
}
