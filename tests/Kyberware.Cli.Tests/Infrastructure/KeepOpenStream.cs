using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// Passes everything through to an inner stream but ignores disposal, so a command can dispose what
/// it opened while the test still reads the inner stream afterwards.
/// </summary>
internal sealed class KeepOpenStream : Stream
{
    [SuppressMessage(
        "Reliability",
        "CA2213:Disposable fields should be disposed",
        Justification = "The inner stream belongs to the test, which reads it after the command disposed this wrapper.")]
    private readonly Stream _inner;

    public KeepOpenStream(Stream inner)
    {
        _inner = inner;
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => _inner.CanWrite;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush() => _inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _inner.ReadAsync(buffer, cancellationToken);

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => _inner.SetLength(value);

    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        _inner.WriteAsync(buffer, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        // The inner stream belongs to the test: it is flushed, never closed.
        if (disposing)
        {
            _inner.Flush();
        }

        base.Dispose(disposing);
    }
}
