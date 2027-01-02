namespace Kyberware.Analytics.Postgres;

/// <summary>
/// Keeps what a Parquet writer writes until <see cref="MoveToAsync"/>, and knows the position in the complete file.
/// </summary>
/// <remarks>
/// Parquet.Net writes the pages of a column synchronously, which Kestrel refuses on a response body
/// (<c>AllowSynchronousIO</c> is off). The end of the file has the position of each group, so the position goes on after a move.
/// </remarks>
internal sealed class ParquetGroupBuffer : Stream
{
    private readonly MemoryStream _group = new();
    private long _moved;

    /// <inheritdoc />
    public override bool CanRead => false;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => true;

    /// <inheritdoc />
    public override long Length => _moved + _group.Length;

    /// <inheritdoc />
    public override long Position
    {
        get => _moved + _group.Position;
        set => throw new NotSupportedException();
    }

    /// <summary>Moves all bytes of the buffer to a stream.</summary>
    /// <param name="destination">The stream.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the stream has the bytes.</returns>
    public async Task MoveToAsync(Stream destination, CancellationToken ct)
    {
        _group.Position = 0;
        await _group.CopyToAsync(destination, ct);
        _moved += _group.Length;
        _group.SetLength(0);
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => _group.Write(buffer, offset, count);

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer) => _group.Write(buffer);

    /// <inheritdoc />
    public override void WriteByte(byte value) => _group.WriteByte(value);

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _group.Dispose();
        }

        base.Dispose(disposing);
    }
}
