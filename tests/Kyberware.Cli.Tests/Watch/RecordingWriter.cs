using System.Globalization;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// Standard output for the screen tests: keeps every text written in one call apart, counts the flushes, can fail
/// every write with an <see cref="IOException"/>, and can hold a write until the test lets it go, to show what another
/// thread does meanwhile. Writes <c>write</c> to an optional log, so a test can check the order against other events.
/// </summary>
internal sealed class RecordingWriter : StringWriter
{
    /// <summary>Guards the writes.</summary>
    private readonly Lock _gate = new();

    /// <summary>The texts written, one per call.</summary>
    private readonly List<string> _writes = [];

    /// <summary>Creates the writer.</summary>
    /// <param name="log">Receives <c>write</c> for every write, or <see langword="null"/>.</param>
    public RecordingWriter(Action<string>? log = null)
        : base(CultureInfo.InvariantCulture)
    {
        Log = log;
    }

    /// <summary>Receives <c>write</c> for every write, or <see langword="null"/>.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Creates the exception every write throws, or <see langword="null"/> for writes that work.</summary>
    public Func<IOException>? Failure { get; set; }

    /// <summary>When set, the next write signals <see cref="Holding"/> and waits until this is set.</summary>
    public ManualResetEventSlim? Release { get; set; }

    /// <summary>Set by a write that waits for <see cref="Release"/>.</summary>
    public ManualResetEventSlim Holding { get; } = new();

    /// <summary>How often the writer was flushed.</summary>
    public int Flushes { get; private set; }

    /// <summary>The texts written, one per call, in order.</summary>
    public IReadOnlyList<string> Writes
    {
        get
        {
            lock (_gate)
            {
                return [.. _writes];
            }
        }
    }

    /// <summary>Everything written so far.</summary>
    public string Text
    {
        get
        {
            lock (_gate)
            {
                return string.Concat(_writes);
            }
        }
    }

    /// <inheritdoc/>
    public override void Write(string? value)
    {
        if (Failure is { } failure)
        {
            throw failure();
        }

        if (Release is { } release)
        {
            Release = null;
            Holding.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        }

        lock (_gate)
        {
            _writes.Add(value ?? string.Empty);
        }

        Log?.Invoke("write");
        base.Write(value);
    }

    /// <inheritdoc/>
    public override void Flush()
    {
        Flushes++;
        base.Flush();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Holding.Dispose();
        }

        base.Dispose(disposing);
    }
}
