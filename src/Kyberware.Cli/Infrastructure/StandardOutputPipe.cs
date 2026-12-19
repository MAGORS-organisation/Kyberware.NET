using Microsoft.Win32.SafeHandles;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Opens standard output as a byte stream that reports a reader that went away, for output that runs until its reader
/// stops reading: <c>kyberware watch --json | head</c>, <c>kyberware export -o - | head -c 100</c>,
/// <c>Select-Object -First</c>.
/// </summary>
/// <remarks>
/// <para>
/// .NET's console stream counts a write to a closed pipe as a success: it ignores EPIPE on Unix, and
/// <c>ERROR_NO_DATA</c> and <c>ERROR_BROKEN_PIPE</c> on Windows. A feed would then run until Ctrl+C, and a download into
/// <c>| head</c> would end with exit code 0. A <see cref="FileStream"/> over the same handle throws
/// <see cref="IOException"/> instead; the runtime ignores SIGPIPE, so on Unix the write fails with EPIPE rather than
/// ending the process.
/// </para>
/// <para>
/// Only a redirected standard output that cannot seek (a pipe, a socket or a device) gets the file stream. A terminal
/// and a file keep the console stream: a file stream over a file writes at a position of its own, so it would overwrite
/// what standard error writes to the same file (<c>&gt; out.txt 2&gt;&amp;1</c>).
/// </para>
/// </remarks>
internal static class StandardOutputPipe
{
    /// <summary>The descriptor of standard output on Unix.</summary>
    private const int UnixStandardOutput = 1;

    /// <summary>Opens the standard output of the process as bytes.</summary>
    /// <returns>The stream, which the caller disposes; disposing it leaves standard output open.</returns>
    public static Stream Open()
    {
        if (Console.IsOutputRedirected)
        {
            nint handle = OperatingSystem.IsWindows() ? SafeNativeMethods.GetStdHandle(SafeNativeMethods.StdOutputHandle) : UnixStandardOutput;
            if (TryOpen(handle) is { } pipe)
            {
                return pipe;
            }
        }

        return Console.OpenStandardOutput();
    }

    /// <summary>Opens a handle as a stream that reports a closed pipe, when the handle cannot seek.</summary>
    /// <param name="handle">The handle; it stays open when the stream is disposed.</param>
    /// <returns>
    /// The stream, unbuffered; or <see langword="null"/> when the handle is not valid, can seek (a file) or cannot be
    /// opened as a stream.
    /// </returns>
    internal static Stream? TryOpen(nint handle)
    {
        SafeFileHandle? borrowed = new(handle, ownsHandle: false);
        FileStream? stream = null;
        try
        {
            if (borrowed.IsInvalid)
            {
                return null;
            }

            stream = new FileStream(borrowed, FileAccess.Write, bufferSize: 0);
            borrowed = null; // The stream disposes it now; the handle itself is never closed.
            if (stream.CanSeek)
            {
                return null;
            }

            FileStream pipe = stream;
            stream = null;
            return pipe;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Not a handle a stream can write (for example a closed descriptor): the console stream serves instead.
            return null;
        }
        finally
        {
            stream?.Dispose();
            borrowed?.Dispose();
        }
    }
}
