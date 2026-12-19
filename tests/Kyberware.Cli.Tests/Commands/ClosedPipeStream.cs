namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// Standard output as bytes after its reader went away (<c>| head</c>, <c>Select-Object -First</c>):
/// every write throws, flushing an empty buffer does not.
/// </summary>
internal sealed class ClosedPipeStream : Stream
{
    /// <summary>Creates the exception every write throws.</summary>
    private readonly Func<IOException> _failure;

    /// <summary>Creates the stream.</summary>
    /// <param name="failure">Creates the exception every write throws, a new one each time.</param>
    public ClosedPipeStream(Func<IOException> failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        _failure = failure;
    }

    /// <summary>How many writes were attempted.</summary>
    public int Writes { get; private set; }

    /// <inheritdoc />
    public override bool CanRead => false;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => true;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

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

    /// <summary>Throws the failure.</summary>
    /// <param name="buffer">Ignored.</param>
    /// <param name="offset">Ignored.</param>
    /// <param name="count">Ignored.</param>
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    /// <summary>Throws the failure.</summary>
    /// <param name="buffer">Ignored.</param>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Writes++;
        throw _failure();
    }

    /// <summary>Ends with the failure, or with the cancellation when the token is cancelled.</summary>
    /// <param name="buffer">Ignored.</param>
    /// <param name="cancellationToken">A cancelled token ends the write with its cancellation.</param>
    /// <returns>A faulted task.</returns>
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        Writes++;
        return ValueTask.FromException(_failure());
    }

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
}
