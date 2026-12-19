using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Kyberware.Cli.Output;

/// <summary>
/// A write-only stream that makes UTF-8 text safe for a terminal on its way to another stream, for a
/// text download copied to standard output while that is a terminal: every C0 and C1 control
/// character other than a tab, a line feed and the carriage return of a CR LF pair becomes U+FFFD
/// (<see cref="TerminalText.Replacement"/>), as do bytes that are not valid UTF-8.
/// </summary>
/// <remarks>
/// The decoder keeps the bytes of a character split across two writes until the character is whole,
/// and a carriage return at the end of a write waits for the next one to see whether a line feed
/// follows. <see cref="CompleteAsync"/> settles what is still held at the end. The stream never
/// disposes the stream it writes to.
/// </remarks>
internal sealed class TerminalTextStream : Stream
{
    /// <summary>Where the safe text goes.</summary>
    [SuppressMessage(
        "Reliability",
        "CA2213:Disposable fields should be disposed",
        Justification = "The inner stream is standard output, which belongs to the caller.")]
    private readonly Stream _inner;

    /// <summary>Decodes the bytes as UTF-8; invalid bytes become U+FFFD.</summary>
    private readonly Decoder _decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetDecoder();

    /// <summary>Encodes the safe text as UTF-8 again.</summary>
    private readonly Encoder _encoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetEncoder();

    /// <summary>Whether the last character so far was a carriage return, held until the next one is known.</summary>
    private bool _pendingCarriageReturn;

    /// <summary>Creates the stream.</summary>
    /// <param name="inner">Where the safe text goes; not disposed by this stream.</param>
    public TerminalTextStream(Stream inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    /// <inheritdoc/>
    public override bool CanRead => false;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => true;

    /// <inheritdoc/>
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>
    /// Writes what is still held at the end of the text: a character whose bytes are incomplete and a
    /// carriage return without a line feed, each as U+FFFD; then flushes the inner stream.
    /// </summary>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when everything is written.</returns>
    public async Task CompleteAsync(CancellationToken cancellationToken)
    {
        byte[] rest = Transform([], flush: true);
        if (rest.Length > 0)
        {
            await _inner.WriteAsync(rest, cancellationToken);
        }

        await _inner.FlushAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public override void Flush() => _inner.Flush();

    /// <inheritdoc/>
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc/>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        byte[] safe = Transform(buffer, flush: false);
        if (safe.Length > 0)
        {
            _inner.Write(safe);
        }
    }

    /// <inheritdoc/>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc/>
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        byte[] safe = Transform(buffer.Span, flush: false);
        if (safe.Length > 0)
        {
            await _inner.WriteAsync(safe, cancellationToken);
        }
    }

    /// <summary>Decodes bytes, replaces the unsafe characters and encodes the text again.</summary>
    /// <param name="bytes">The next bytes of the text.</param>
    /// <param name="flush">Whether the text ends here, so nothing may be held back.</param>
    /// <returns>The safe bytes to write; empty when everything is still held.</returns>
    private byte[] Transform(ReadOnlySpan<byte> bytes, bool flush)
    {
        char[] decoded = new char[_decoder.GetCharCount(bytes, flush)];
        int count = _decoder.GetChars(bytes, decoded, flush);

        // A carriage return held from the last write may add one character, the end of the text another.
        char[] text = new char[count + 2];
        int length = 0;
        for (int i = 0; i < count; i++)
        {
            char c = decoded[i];
            if (_pendingCarriageReturn)
            {
                _pendingCarriageReturn = false;
                if (c == '\n')
                {
                    text[length++] = '\r';
                    text[length++] = '\n';
                    continue;
                }

                text[length++] = TerminalText.Replacement;
            }

            if (c == '\r')
            {
                _pendingCarriageReturn = true;
                continue;
            }

            text[length++] = TerminalText.IsUnsafeInText(c) ? TerminalText.Replacement : c;
        }

        if (flush && _pendingCarriageReturn)
        {
            _pendingCarriageReturn = false;
            text[length++] = TerminalText.Replacement;
        }

        ReadOnlySpan<char> safe = text.AsSpan(0, length);
        byte[] encoded = new byte[_encoder.GetByteCount(safe, flush)];
        _ = _encoder.GetBytes(safe, encoded, flush);
        return encoded;
    }
}
