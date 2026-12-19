namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// A read-only stream that hands out its content in the chunks it was given, one chunk (or less, when
/// the buffer is smaller) per read, so a test decides where the blocks of a copy end, for example in
/// the middle of a UTF-8 character or between CR and LF.
/// </summary>
internal sealed class ChunkedStream : Stream
{
    private readonly Queue<byte[]> _chunks;

    private byte[] _current = [];

    private int _position;

    public ChunkedStream(params byte[][] chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        _chunks = new Queue<byte[]>(chunks);
    }

    /// <summary>How many reads returned data.</summary>
    public int Reads { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        while (_position >= _current.Length)
        {
            if (!_chunks.TryDequeue(out byte[]? next))
            {
                return 0;
            }

            _current = next;
            _position = 0;
        }

        int count = Math.Min(buffer.Length, _current.Length - _position);
        _current.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        Reads++;
        return count;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
