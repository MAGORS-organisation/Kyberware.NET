namespace Kyberware.Cli.Tests.Http;

/// <summary>
/// A read-only stream that yields some bytes and then, instead of ending, throws an
/// <see cref="IOException"/>, as a connection that breaks off in the middle of a streamed answer does.
/// </summary>
internal sealed class BreakingStream : Stream
{
    private readonly byte[] _content;
    private readonly bool _breakAtEnd;
    private int _position;

    /// <summary>Creates the stream over <paramref name="content"/>; with <paramref name="breakAtEnd"/> the end is an error.</summary>
    public BreakingStream(byte[] content, bool breakAtEnd)
    {
        _content = content;
        _breakAtEnd = breakAtEnd;
    }

    /// <summary>Whether a read reached the end of the content: it returned 0 bytes or threw.</summary>
    public bool EndReached { get; private set; }

    /// <summary>Runs when a read reaches the end of the content, before it returns or throws; for example to press Ctrl+C there.</summary>
    public Action? OnEnd { get; init; }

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
        if (_position >= _content.Length)
        {
            EndReached = true;
            OnEnd?.Invoke();
            if (_breakAtEnd)
            {
                throw new IOException("The connection broke off.");
            }

            return 0;
        }

        int count = Math.Min(buffer.Length, _content.Length - _position);
        _content.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            int count = Read(buffer.Span);

            // A cancellation while the read waited (see OnEnd) wins, as on a real connection.
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(count);
        }
        catch (IOException ex)
        {
            return ValueTask.FromException<int>(ex);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
