namespace Kyberware.Control.Features.Links;

/// <summary>The body of a request up to a number of bytes. After them, the stream ends as if the body ended there.</summary>
/// <param name="body">The body. The caller owns it.</param>
/// <param name="most">The most bytes of the body.</param>
internal sealed class LimitedBody(Stream body, long most) : Stream
{
    private long _left = most;

    /// <summary>Whether the body has more bytes. A reader that found the end of the stream has the correct value.</summary>
    internal bool IsTooLarge { get; private set; }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = IsTooLarge ? 0 : await body.ReadAsync(buffer, cancellationToken);
        IsTooLarge |= read > _left;
        read = (int)Math.Min(read, _left);
        _left -= read;

        return read;
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
