using System.Globalization;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The <c>--verbose</c> lines and notices of the API clients (and of the token source, which writes through them)
/// while <c>kyberware watch</c> runs. The clients log from whichever thread runs a request, and nothing but the panel
/// may write to the terminal while it is open, so from <see cref="Hold"/> on the lines are queued.
/// </summary>
/// <remarks>
/// <para>
/// Before <see cref="Hold"/> every line is written at once. While held, the session takes the verbose lines every tick
/// in the feed (and in the panel when standard error is redirected), or <see cref="Release"/> writes them after the
/// panel closed; at most the last <see cref="HeldLines"/> are kept, after a line that says how many were dropped. The
/// session takes the notices every tick: the panel shows them, the feed writes them to standard error.
/// </para>
/// <para>
/// Thread-safe. The writers are called outside the lock and must not route back into this log; the CLI's own writers
/// (<c>CliContext.WriteVerbose</c> and the output writer) are never routed. Credentials never reach these lines: the
/// client logs no header.
/// </para>
/// </remarks>
internal sealed class WatchLog
{
    /// <summary>The most verbose lines kept while held.</summary>
    public const int HeldLines = 200;

    /// <summary>Guards the queues and the holding state.</summary>
    private readonly Lock _gate = new();

    /// <summary>Writes a verbose line to standard error.</summary>
    private readonly Action<string> _writeVerbose;

    /// <summary>Writes a notice as an information line.</summary>
    private readonly Action<string> _writeNotice;

    /// <summary>The verbose lines kept, oldest first.</summary>
    private readonly Queue<string> _verbose = new();

    /// <summary>The notices kept, oldest first.</summary>
    private readonly Queue<string> _notices = new();

    /// <summary>The verbose lines dropped since the last time the lines were taken.</summary>
    private int _dropped;

    /// <summary>Whether lines are queued instead of written.</summary>
    private bool _holding;

    /// <summary>Creates the log.</summary>
    /// <param name="writeVerbose">Writes a verbose line, for example <c>CliContext.WriteVerbose</c>.</param>
    /// <param name="writeNotice">Writes a notice, for example the output writer's <c>Info</c>.</param>
    public WatchLog(Action<string> writeVerbose, Action<string> writeNotice)
    {
        ArgumentNullException.ThrowIfNull(writeVerbose);
        ArgumentNullException.ThrowIfNull(writeNotice);

        _writeVerbose = writeVerbose;
        _writeNotice = writeNotice;
    }

    /// <summary>Takes a verbose line: written at once, or queued while held.</summary>
    /// <param name="line">The line.</param>
    public void Verbose(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        lock (_gate)
        {
            if (_holding)
            {
                _verbose.Enqueue(line);
                if (_verbose.Count > HeldLines)
                {
                    _ = _verbose.Dequeue();
                    _dropped++;
                }

                return;
            }
        }

        _writeVerbose(line);
    }

    /// <summary>Takes a notice of the client, such as an announced wait: written at once, or queued while held.</summary>
    /// <param name="line">The notice.</param>
    public void Notice(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        lock (_gate)
        {
            if (_holding)
            {
                _notices.Enqueue(line);
                return;
            }
        }

        _writeNotice(line);
    }

    /// <summary>Starts queueing: the session is about to start.</summary>
    public void Hold()
    {
        lock (_gate)
        {
            _holding = true;
        }
    }

    /// <summary>
    /// Takes the queued verbose lines, oldest first, after a line that says how many were dropped when more than
    /// <see cref="HeldLines"/> came.
    /// </summary>
    /// <returns>The lines; empty when none are queued.</returns>
    public IReadOnlyList<string> TakeVerbose()
    {
        lock (_gate)
        {
            return [.. TakeVerboseLocked()];
        }
    }

    /// <summary>Takes the oldest queued notice.</summary>
    /// <returns>The notice, or <see langword="null"/> when none is queued.</returns>
    public string? TakeNotice()
    {
        lock (_gate)
        {
            return _notices.TryDequeue(out string? notice) ? notice : null;
        }
    }

    /// <summary>
    /// Stops queueing and writes the queued verbose lines (the panel is closed now). Queued notices are dropped: they
    /// announced waits of a session that is over.
    /// </summary>
    public void Release()
    {
        List<string> lines;
        lock (_gate)
        {
            _holding = false;
            lines = TakeVerboseLocked();
            _notices.Clear();
        }

        foreach (string line in lines)
        {
            _writeVerbose(line);
        }
    }

    /// <summary>The line that says how many verbose lines were dropped.</summary>
    /// <param name="count">How many.</param>
    /// <returns>For example <c>12 earlier lines of --verbose were dropped.</c></returns>
    internal static string DroppedLine(int count) =>
        count == 1
            ? "1 earlier line of --verbose was dropped."
            : string.Create(CultureInfo.InvariantCulture, $"{count} earlier lines of --verbose were dropped.");

    /// <summary>Takes the queued verbose lines; the caller holds the lock.</summary>
    /// <returns>The lines.</returns>
    private List<string> TakeVerboseLocked()
    {
        List<string> lines = new(_verbose.Count + 1);
        if (_dropped > 0)
        {
            lines.Add(DroppedLine(_dropped));
            _dropped = 0;
        }

        lines.AddRange(_verbose);
        _verbose.Clear();
        return lines;
    }
}
