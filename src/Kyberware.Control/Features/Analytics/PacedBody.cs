namespace Kyberware.Control.Features.Analytics;

/// <summary>The body of the answer of an export. It ends an export whose client takes the file too slowly.</summary>
/// <remarks>
/// Only the time in which the control plane waits for the client counts, and not the time of its queries. After
/// <see cref="Tolerance"/> of it, the client must have taken <see cref="BytesPerSecond"/> on average.
/// </remarks>
/// <param name="body">The body of the answer.</param>
/// <param name="timeProvider">Clock.</param>
/// <param name="end">Ends the export. It must also end a write that waits.</param>
internal sealed class PacedBody(Stream body, TimeProvider timeProvider, Action end) : Stream
{
    /// <summary>How many bytes a client must take in one second, on average.</summary>
    internal const int BytesPerSecond = 64 * 1024;

    /// <summary>The size of one write. With a larger one, a client that is fast enough would show it too late.</summary>
    private const int PartSize = 32 * 1024;

    /// <summary>How long the control plane waits for each client, also for one that takes nothing.</summary>
    internal static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(30);

    private readonly ITimer _alarm = timeProvider.CreateTimer(_ => end(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    private long _bytes;
    private TimeSpan _waited;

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
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        for (int start = 0; start < buffer.Length; start += PartSize)
        {
            ReadOnlyMemory<byte> part = buffer.Slice(start, Math.Min(PartSize, buffer.Length - start));
            _bytes += part.Length;
            await WaitForClientAsync(body.WriteAsync(part, cancellationToken));
        }
    }

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) =>
        WaitForClientAsync(new ValueTask(body.FlushAsync(cancellationToken)));

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await _alarm.DisposeAsync();
        await base.DisposeAsync();
    }

    private async Task WaitForClientAsync(ValueTask write)
    {
        if (write.IsCompleted)
        {
            await write;
            return;
        }

        long start = timeProvider.GetTimestamp();
        TimeSpan longest = TimeSpan.FromSeconds(Math.Max(Tolerance.TotalSeconds, (double)_bytes / BytesPerSecond));
        _ = _alarm.Change(longest > _waited ? longest - _waited : TimeSpan.Zero, Timeout.InfiniteTimeSpan);

        try
        {
            await write;
        }
        finally
        {
            _ = _alarm.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _waited += timeProvider.GetElapsedTime(start);
        }
    }
}
