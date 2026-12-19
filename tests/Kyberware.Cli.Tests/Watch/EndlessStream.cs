using System.Text;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// A body that never ends and never completes an event once its prefix is read: the prefix, then a pattern repeated
/// forever, such as <c>a</c> after <c>data: </c> (an endless line) or <c>data: x\n</c> (lines without the blank line
/// that ends an event). Every read returns at once; at most <see cref="MaxRead"/> bytes per read unless the reader asks
/// for less. Counts the bytes read and whether it was disposed.
/// </summary>
internal sealed class EndlessStream : Stream
{
    /// <summary>The most bytes one read returns.</summary>
    public const int MaxRead = 4096;

    /// <summary>The bytes before the pattern.</summary>
    private readonly byte[] _prefix;

    /// <summary>The bytes repeated after the prefix.</summary>
    private readonly byte[] _pattern;

    /// <summary>The position in the prefix and then in the repeated pattern.</summary>
    private long _position;

    /// <summary>Creates the body.</summary>
    /// <param name="prefix">The text before the pattern, UTF-8.</param>
    /// <param name="pattern">The text repeated forever, UTF-8; not empty.</param>
    public EndlessStream(string prefix, string pattern)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        _prefix = Encoding.UTF8.GetBytes(prefix);
        _pattern = Encoding.UTF8.GetBytes(pattern);
    }

    /// <summary>The bytes read so far.</summary>
    public long BytesRead => _position;

    /// <summary>The bytes of the repeated pattern read so far, after the prefix.</summary>
    public long PatternBytesRead => Math.Max(0, _position - _prefix.Length);

    /// <summary>Whether the body was disposed.</summary>
    public bool IsDisposed { get; private set; }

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

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer)
    {
        int count = Math.Min(buffer.Length, MaxRead);
        for (int i = 0; i < count; i++)
        {
            buffer[i] = _position < _prefix.Length
                ? _prefix[_position]
                : _pattern[(_position - _prefix.Length) % _pattern.Length];
            _position++;
        }

        return count;
    }

    /// <inheritdoc/>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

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

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }
}
