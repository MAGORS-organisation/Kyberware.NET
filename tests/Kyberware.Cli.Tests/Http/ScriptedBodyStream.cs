namespace Kyberware.Cli.Tests.Http;

/// <summary>
/// A read-only response body for the fake server. It yields its content and then, as the test chose,
/// ends; breaks off with an exception, as a dropped connection does; or holds the connection open
/// without sending more, as a live event stream between two events or a stalled download does.
/// </summary>
/// <remarks>
/// The content is read synchronously: every read that finds content left returns at once. A held body
/// answers a read after the content only when the read's token is cancelled
/// (<see cref="OperationCanceledException"/>) or the body is disposed (0, the end). One reader at a
/// time; disposing from another thread while a read waits is safe.
/// </remarks>
internal sealed class ScriptedBodyStream : Stream
{
    /// <summary>What the body yields.</summary>
    private readonly byte[] _content;

    /// <summary>Creates the exception every read after the content throws, or <see langword="null"/>.</summary>
    private readonly Func<Exception>? _failure;

    /// <summary>Whether a read after the content waits instead of returning the end.</summary>
    private readonly bool _holdOpen;

    /// <summary>Completed when the body is disposed, which ends a waiting read.</summary>
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The number of content bytes read so far.</summary>
    private int _position;

    /// <summary>Creates the body.</summary>
    /// <param name="content">What the body yields before its end.</param>
    /// <param name="failure">
    /// Creates the exception every read after the content throws; <see langword="null"/> for a body that
    /// ends or is held open.
    /// </param>
    /// <param name="holdOpen">Whether a read after the content waits for cancellation or disposal instead of ending.</param>
    /// <exception cref="ArgumentException">Both a failure and holding open were asked for.</exception>
    public ScriptedBodyStream(byte[] content, Func<Exception>? failure = null, bool holdOpen = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (failure is not null && holdOpen)
        {
            throw new ArgumentException("A body either breaks off or is held open, not both.", nameof(holdOpen));
        }

        _content = content;
        _failure = failure;
        _holdOpen = holdOpen;
    }

    /// <summary>Whether the body was disposed, for example by the reader that gave up on it.</summary>
    public bool IsDisposed => _closed.Task.IsCompleted;

    /// <summary>Whether a read found the content used up: it returned the end, threw or started to wait.</summary>
    public bool EndReached { get; private set; }

    /// <summary>
    /// Runs once, when a read first finds the content used up, before it ends, throws or waits; for
    /// example to press Ctrl+C or a key while a download stalls or a stream is held open.
    /// </summary>
    public Action? OnEnd { get; init; }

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
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>
    /// Copies content; after the content throws the failure, waits until the body is disposed when it is
    /// held open (a synchronous read has no token), or returns the end.
    /// </summary>
    /// <param name="buffer">Where the bytes go.</param>
    /// <returns>The number of bytes copied; 0 at the end.</returns>
    public override int Read(Span<byte> buffer)
    {
        if (TryCopy(buffer, out int count))
        {
            return count;
        }

        if (_failure is not null)
        {
            throw _failure();
        }

        if (_holdOpen)
        {
            _closed.Task.GetAwaiter().GetResult();
        }

        return 0;
    }

    /// <summary>
    /// Copies content at once; after the content ends with the failure, waits for cancellation or
    /// disposal when the body is held open, or returns the end.
    /// </summary>
    /// <param name="buffer">Where the bytes go.</param>
    /// <param name="cancellationToken">Ends a waiting read with <see cref="OperationCanceledException"/>.</param>
    /// <returns>The number of bytes copied; 0 at the end.</returns>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<int>(cancellationToken);
        }

        if (TryCopy(buffer.Span, out int count))
        {
            return ValueTask.FromResult(count);
        }

        if (_failure is not null)
        {
            return ValueTask.FromException<int>(_failure());
        }

        return _holdOpen ? new ValueTask<int>(WaitUntilDisposedAsync(cancellationToken)) : ValueTask.FromResult(0);
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Ends every waiting read with the end of the body.</summary>
    /// <param name="disposing">Whether the call comes from <see cref="Stream.Dispose()"/>.</param>
    protected override void Dispose(bool disposing)
    {
        _ = _closed.TrySetResult();
        base.Dispose(disposing);
    }

    /// <summary>Copies the next content bytes, as many as fit.</summary>
    /// <param name="buffer">Where the bytes go.</param>
    /// <param name="count">The number of bytes copied.</param>
    /// <returns><see langword="false"/> when the content is used up.</returns>
    private bool TryCopy(Span<byte> buffer, out int count)
    {
        int remaining = _content.Length - _position;
        if (remaining <= 0)
        {
            if (!EndReached)
            {
                EndReached = true;
                OnEnd?.Invoke();
            }

            count = 0;
            return false;
        }

        count = Math.Min(buffer.Length, remaining);
        _content.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return true;
    }

    /// <summary>Waits until the body is disposed or the read is cancelled.</summary>
    /// <param name="cancellationToken">Ends the wait with <see cref="OperationCanceledException"/>.</param>
    /// <returns>0, the end of the body, once it is disposed.</returns>
    private async Task<int> WaitUntilDisposedAsync(CancellationToken cancellationToken)
    {
        await _closed.Task.WaitAsync(cancellationToken);
        return 0;
    }
}
