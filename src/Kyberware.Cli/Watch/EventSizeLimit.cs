using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Cli.Watch;

/// <summary>
/// A read-only view of an event stream's body that counts the bytes read since the parser last completed an event,
/// and refuses more than <see cref="MaxEventBytes"/> of them with E6 (<see cref="StreamErrors.Unreadable"/>).
/// </summary>
/// <remarks>
/// The parser buffers a whole event, and the idle limit of the session counts completed events, so a body that never
/// completes one (an endless <c>data:</c> line, bytes without a blank line) would grow memory without ever looking
/// stalled. The reader calls <see cref="Reset"/> after every event the parser yields. The view does not own the body:
/// disposing it leaves the body open.
/// </remarks>
internal sealed class EventSizeLimit : Stream
{
    /// <summary>The most bytes one event may take; a snapshot is under 200 bytes.</summary>
    public const int MaxEventBytes = 65_536;

    /// <summary>The body.</summary>
    [SuppressMessage(
        "Reliability",
        "CA2213:Disposable fields should be disposed",
        Justification = "The view does not own the body: the reader disposes it.")]
    private readonly Stream _inner;

    /// <summary>The bytes read since the last completed event.</summary>
    private long _count;

    /// <summary>Creates the view.</summary>
    /// <param name="inner">The body; not owned.</param>
    public EventSizeLimit(Stream inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <inheritdoc/>
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Starts the count again: the parser completed an event.</summary>
    public void Reset() => _count = 0;

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => Counted(_inner.Read(buffer, offset, count));

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer) => Counted(_inner.Read(buffer));

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Counted(await _inner.ReadAsync(buffer, cancellationToken));

    /// <inheritdoc/>
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Counted(await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

    /// <inheritdoc/>
    public override void Flush()
    {
    }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Adds the bytes of a read to the count.</summary>
    /// <param name="read">The bytes the read returned.</param>
    /// <returns><paramref name="read"/>.</returns>
    /// <exception cref="CliException">More than <see cref="MaxEventBytes"/> were read since the last completed event (E6).</exception>
    private int Counted(int read)
    {
        _count += read;
        if (_count > MaxEventBytes)
        {
            throw StreamErrors.Unreadable();
        }

        return read;
    }
}
