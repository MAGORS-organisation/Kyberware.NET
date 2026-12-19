using System.Text;

namespace Kyberware.Cli.Tests.Watch;

/// <summary>
/// A body the test feeds while it is read, as a live event stream arrives: <see cref="Push(string)"/> makes text
/// available, <see cref="End"/> ends the body cleanly and <see cref="Fail"/> breaks it off, each after the text pushed
/// before. A read waits while nothing is available, until its token is cancelled or the body is disposed (the end). A
/// waiting read is resumed on the thread that pushes, so a push from a scheduled action of <see cref="VirtualTime"/>
/// reaches the reader before the clock moves on.
/// </summary>
internal sealed class PushStream : Stream
{
    /// <summary>Guards the state.</summary>
    private readonly Lock _gate = new();

    /// <summary>The bytes pushed and not read yet.</summary>
    private readonly Queue<byte> _pending = new();

    /// <summary>Completed when something changes for a waiting read; <see langword="null"/> while none waits.</summary>
    private TaskCompletionSource? _changed;

    /// <summary>Whether the body ends after the pending bytes.</summary>
    private bool _ended;

    /// <summary>The failure after the pending bytes, or <see langword="null"/>.</summary>
    private Exception? _failure;

    /// <summary>Creates the body with text already available.</summary>
    /// <param name="initial">The text available from the start; empty for none.</param>
    public PushStream(string initial = "")
    {
        ArgumentNullException.ThrowIfNull(initial);
        foreach (byte value in Encoding.UTF8.GetBytes(initial))
        {
            _pending.Enqueue(value);
        }
    }

    /// <summary>Whether the body was disposed.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>Whether a waiting read ended because its token was cancelled.</summary>
    public bool ReadCancelled { get; private set; }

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

    /// <summary>Makes text available to the reader.</summary>
    /// <param name="text">The text, UTF-8.</param>
    public void Push(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        TaskCompletionSource? changed;
        lock (_gate)
        {
            foreach (byte value in Encoding.UTF8.GetBytes(text))
            {
                _pending.Enqueue(value);
            }

            changed = Take();
        }

        changed?.TrySetResult();
    }

    /// <summary>Ends the body cleanly after the text pushed so far.</summary>
    public void End()
    {
        TaskCompletionSource? changed;
        lock (_gate)
        {
            _ended = true;
            changed = Take();
        }

        changed?.TrySetResult();
    }

    /// <summary>Breaks the body off after the text pushed so far.</summary>
    /// <param name="failure">The failure the read throws, for example an <see cref="IOException"/>.</param>
    public void Fail(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        TaskCompletionSource? changed;
        lock (_gate)
        {
            _failure = failure;
            changed = Take();
        }

        changed?.TrySetResult();
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                if (_pending.Count > 0)
                {
                    int count = Math.Min(buffer.Length, _pending.Count);
                    Span<byte> target = buffer.Span;
                    for (int i = 0; i < count; i++)
                    {
                        target[i] = _pending.Dequeue();
                    }

                    return count;
                }

                if (_failure is not null)
                {
                    throw _failure;
                }

                if (_ended || IsDisposed)
                {
                    return 0;
                }

                // Continuations run on the thread that completes the source, so a push resumes the reader at once.
                _changed ??= new TaskCompletionSource();
                changed = _changed.Task;
            }

            using (cancellationToken.Register(Cancel))
            {
                await changed;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                lock (_gate)
                {
                    ReadCancelled = true;
                }

                throw new OperationCanceledException(cancellationToken);
            }
        }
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
        TaskCompletionSource? changed;
        lock (_gate)
        {
            IsDisposed = true;
            changed = Take();
        }

        changed?.TrySetResult();
        base.Dispose(disposing);
    }

    /// <summary>Wakes a waiting read whose token was cancelled.</summary>
    private void Cancel()
    {
        TaskCompletionSource? changed;
        lock (_gate)
        {
            changed = Take();
        }

        changed?.TrySetResult();
    }

    /// <summary>Takes the source of a waiting read; the caller holds the lock.</summary>
    /// <returns>The source, or <see langword="null"/> when no read waits.</returns>
    private TaskCompletionSource? Take()
    {
        TaskCompletionSource? changed = _changed;
        _changed = null;
        return changed;
    }
}
