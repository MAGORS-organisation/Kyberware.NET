using System.Globalization;
using System.Text;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Http;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Every local file the commands read or write: rules files, import input and reports, QR images,
/// and downloads such as reports and exports. <c>-</c> reads standard input as raw bytes. Text is
/// decoded by its byte order mark (UTF-8, UTF-16 or UTF-32) and otherwise as strict UTF-8, so a file
/// saved by Windows PowerShell reads correctly and a file in a legacy code page is refused instead of
/// read wrong. Writes go to a temporary file in the same directory that is then moved into place.
/// </summary>
/// <remarks>
/// <para>
/// Failures are <see cref="CliException"/>s: a missing file and any other read or write error exit
/// with <see cref="ExitCodes.Usage"/>; text that cannot be decoded and a file over the size limit
/// exit with <see cref="ExitCodes.InvalidData"/>. Paths appear in messages as the user typed them.
/// </para>
/// <para>
/// A download (<see cref="WriteStreamAsync"/>) streams the body into a temporary file that only its
/// owner may read on Unix, flushes it to disk and moves it into place; a body that stops or breaks
/// off exits with <see cref="ExitCodes.ServerError"/>, and in every failure the temporary file is
/// deleted and an existing target is left as it was.
/// </para>
/// </remarks>
internal static class LocalFiles
{
    /// <summary>The file name that stands for standard input or standard output.</summary>
    public const string StandardStream = "-";

    /// <summary>
    /// The help sentence of every option that accepts <c>-</c>, for standard input and standard output
    /// alike: every PowerShell decodes native output piped into a cmdlet, and versions before 7.4 also
    /// re-encode <c>&gt;</c> and native pipes.
    /// </summary>
    public const string StandardStreamHelp =
        "In PowerShell, pipes and > can change non-ASCII and binary data; pass a file name instead.";

    /// <summary>The message for an empty or blank file name.</summary>
    public const string EmptyNameMessage = "The file name is empty.";

    /// <summary>The hint of a download that cannot be written to its file.</summary>
    public const string SaveElsewhereHint = "Save it under another name or in another folder with -o <file>.";

    /// <summary>The hint of a download that stopped or broke off.</summary>
    public const string RunAgainHint = "Run the command again.";

    /// <summary>The longest file name a server may suggest.</summary>
    public const int MaxSuggestedNameLength = 128;

    /// <summary>The size of the blocks a download is copied in.</summary>
    private const int CopyBlockSize = 81_920;

    /// <summary>How often moving a download into place is tried again after a sharing violation on Windows.</summary>
    private const int MoveRetries = 3;

    /// <summary>The Win32 error of a file another handle holds without sharing.</summary>
    private const int SharingViolation = 32;

    /// <summary>The Win32 error of a file region another handle holds locked.</summary>
    private const int LockViolation = 33;

    /// <summary>Why a body could not be read to its end, when the failure says nothing more specific.</summary>
    private const string ConnectionClosed = "the connection closed before the response was complete";

    /// <summary>One mebibyte, for the size message.</summary>
    private const long Mebibyte = 1024 * 1024;

    /// <summary>The end of the message for a file that exists and may not be replaced.</summary>
    private const string AlreadyExistsText = " already exists. Add --force to replace it.";

    /// <summary>The wait between two attempts to move a download into place on Windows.</summary>
    private static readonly TimeSpan MoveRetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>The reserved device names of Windows, which no file can carry.</summary>
    private static readonly string[] DeviceNames =
    [
        "con", "prn", "aux", "nul",
        "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    ];

    /// <summary>Reads a text file, or standard input for <c>-</c>.</summary>
    /// <param name="path">The path as typed, or <c>-</c>.</param>
    /// <param name="stdin">Opens standard input as a byte stream, normally <see cref="CliContext.OpenStandardInput"/>.</param>
    /// <param name="maxBytes">The largest size accepted, in bytes.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The text, without a byte order mark.</returns>
    /// <exception cref="CliException">
    /// The name is empty, the file does not exist or cannot be read (exit code <see cref="ExitCodes.Usage"/>), is larger
    /// than <paramref name="maxBytes"/> or is not valid text in its encoding (exit code
    /// <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static async Task<string> ReadTextAsync(string path, Func<Stream> stdin, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(stdin);

        byte[] bytes;
        if (string.Equals(path, StandardStream, StringComparison.Ordinal))
        {
            bytes = await ReadStandardInputAsync(stdin, maxBytes, cancellationToken);
        }
        else
        {
            bytes = await ReadBytesAsync(path, maxBytes, cancellationToken);
        }

        return Decode(bytes, path);
    }

    /// <summary>Reads a file as bytes.</summary>
    /// <param name="path">The path as typed.</param>
    /// <param name="maxBytes">The largest size accepted, in bytes.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="CliException">
    /// The name is empty, or the file does not exist, is a directory or cannot be read (exit code
    /// <see cref="ExitCodes.Usage"/>), or is larger than <paramref name="maxBytes"/> (exit code
    /// <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static async Task<byte[]> ReadBytesAsync(string path, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        EnsureNamed(path);

        if (Directory.Exists(path))
        {
            throw new CliException("Cannot read " + path + ": it is a directory.", ExitCodes.Usage);
        }

        try
        {
            await using FileStream stream = new(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            });

            if (stream.CanSeek && stream.Length > maxBytes)
            {
                throw TooLarge(path, maxBytes);
            }

            return await ReadLimitedAsync(stream, path, maxBytes, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new CliException("The file " + path + " does not exist.", ExitCodes.Usage, null, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // ArgumentException and NotSupportedException: a name the file system refuses, such as
            // one with a character Windows does not allow.
            throw new CliException("Cannot read " + path + ": " + Reason(ex), ExitCodes.Usage, null, ex);
        }
    }

    /// <summary>
    /// Writes a file through a temporary file in the same directory (<c>&lt;path&gt;.&lt;random&gt;.tmp</c>)
    /// that is then moved into place, so a reader never sees half a file.
    /// </summary>
    /// <param name="path">The path as typed.</param>
    /// <param name="bytes">The content.</param>
    /// <param name="overwrite">Whether an existing file may be replaced (<c>--force</c>).</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the file is in place.</returns>
    /// <exception cref="CliException">
    /// The name is empty, the file exists and <paramref name="overwrite"/> is off, the path is a
    /// directory or a Windows device name, or the file cannot be written (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static async Task WriteBytesAsync(string path, ReadOnlyMemory<byte> bytes, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        _ = CheckWritable(path, overwrite);

        string temporary = path + "." + Path.GetRandomFileName() + ".tmp";
        try
        {
            FileStreamOptions options = new()
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = PrivateFiles.OwnerFileMode;
            }

            await using (FileStream stream = new(temporary, options))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite);
        }
        catch (IOException ex) when (!overwrite && File.Exists(path))
        {
            // Another process created the file between the check and the move.
            throw new CliException(path + AlreadyExistsText, ExitCodes.Usage, null, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new CliException("Cannot write " + path + ": " + Reason(ex), ExitCodes.Usage, null, ex);
        }
        finally
        {
            DeleteQuietly(temporary);
        }
    }

    /// <summary>
    /// The checks a download makes on its target before it sends its request, and again before it reads
    /// the first byte of the body; nothing is written. On Windows with <paramref name="overwrite"/>, an
    /// existing file is opened for writing without sharing and closed at once, so a file another program
    /// holds open is refused now rather than after the whole body arrived.
    /// </summary>
    /// <param name="path">The path as typed; not <c>-</c>.</param>
    /// <param name="overwrite">Whether an existing file may be replaced (<c>--force</c>).</param>
    /// <exception cref="CliException">
    /// The name is empty, a Windows device name (on Windows), or a directory; the file exists and
    /// <paramref name="overwrite"/> is off (<c>&lt;path&gt; already exists. Add --force to replace it.</c>);
    /// or, on Windows, another program holds it open (<c>&lt;path&gt; is open in another program, so it
    /// cannot be replaced.</c>). Exit code <see cref="ExitCodes.Usage"/>.
    /// </exception>
    public static void CheckTarget(string path, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(path);
        bool exists = CheckWritable(path, overwrite);

        if (exists && OperatingSystem.IsWindows())
        {
            try
            {
                FileStream probe = new(path, FileMode.Open, FileAccess.Write, FileShare.None);
                probe.Dispose();
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                throw new CliException(
                    path + " is open in another program, so it cannot be replaced.",
                    ExitCodes.Usage,
                    "Close it there, or save under another name with -o <file>.",
                    ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Any other obstacle, such as a read-only file, is reported where the file is replaced.
            }
        }
    }

    /// <summary>
    /// Saves a download: <see cref="CheckTarget"/> before the first byte is read, then the body is
    /// streamed (<see cref="CopyStreamAsync"/>) into a temporary file beside the target
    /// (<c>&lt;path&gt;.&lt;random&gt;.tmp</c>, created new without sharing and, on Unix, readable and
    /// writable by its owner only), flushed to disk, optionally checked, and moved into place. On
    /// Windows the move is tried again up to 3 times, 100 ms apart, while another program (such as a
    /// virus scanner) briefly holds the target.
    /// </summary>
    /// <param name="path">The path as typed; not <c>-</c>.</param>
    /// <param name="source">The body.</param>
    /// <param name="overwrite">Whether an existing file may be replaced (<c>--force</c>).</param>
    /// <param name="progress">Gets the number of bytes written so far after every block, or <see langword="null"/>.</param>
    /// <param name="idleTimeout">How long the body may send nothing before the download stops.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <param name="beforeMove">
    /// Called with the full path of the temporary file after it was flushed and before it is moved, for
    /// example to check an archive; an exception from it deletes the temporary file, leaves the target
    /// as it was and propagates unchanged. <see langword="null"/> for none.
    /// </param>
    /// <returns>The number of bytes written.</returns>
    /// <exception cref="CliException">
    /// A target check failed, or the file cannot be written (<c>Cannot write &lt;path&gt;: &lt;reason&gt;.</c>
    /// with <see cref="SaveElsewhereHint"/>; a file created meanwhile without <paramref name="overwrite"/>
    /// keeps the already-exists text), exit code <see cref="ExitCodes.Usage"/>; the body stopped or broke
    /// off (<see cref="CopyStreamAsync"/>), exit code <see cref="ExitCodes.ServerError"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>In every failure the temporary file is deleted and an existing target is left as it was.</remarks>
    public static async Task<long> WriteStreamAsync(
        string path,
        Stream source,
        bool overwrite,
        IProgress<long>? progress,
        TimeSpan idleTimeout,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task>? beforeMove = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(source);
        EnsureIdleTimeout(idleTimeout);
        CheckTarget(path, overwrite);

        string temporary = path + "." + Path.GetRandomFileName() + ".tmp";
        try
        {
            long written = await WriteTemporaryAsync(path, temporary, source, progress, idleTimeout, cancellationToken);
            if (beforeMove is not null)
            {
                await beforeMove(Path.GetFullPath(temporary), cancellationToken);
            }

            try
            {
                await MoveIntoPlaceAsync(temporary, path, overwrite, cancellationToken);
            }
            catch (IOException ex) when (!overwrite && File.Exists(path))
            {
                // Another process created the file between the check and the move.
                throw new CliException(path + AlreadyExistsText, ExitCodes.Usage, null, ex);
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                throw CannotWrite(path, ex);
            }

            return written;
        }
        finally
        {
            DeleteQuietly(temporary);
        }
    }

    /// <summary>
    /// Copies a download in blocks of 81,920 bytes and flushes the destination at the end.
    /// </summary>
    /// <param name="source">The body.</param>
    /// <param name="destination">Where the bytes go: a file or standard output.</param>
    /// <param name="progress">Gets the number of bytes copied so far after every block, or <see langword="null"/>.</param>
    /// <param name="idleTimeout">How long the body may send nothing before the download stops.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <returns>The number of bytes copied.</returns>
    /// <exception cref="CliException">
    /// No byte arrived for <paramref name="idleTimeout"/> (<c>The download stopped: no data arrived for
    /// 2 minutes.</c>), or reading the body failed (<c>The download broke off: &lt;reason&gt;.</c>); both
    /// with <see cref="RunAgainHint"/>, exit code <see cref="ExitCodes.ServerError"/> and the cause inner.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>A failure of the destination propagates unchanged, so the caller can word it.</remarks>
    public static async Task<long> CopyStreamAsync(
        Stream source,
        Stream destination,
        IProgress<long>? progress,
        TimeSpan idleTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        EnsureIdleTimeout(idleTimeout);

        byte[] block = new byte[CopyBlockSize];
        long total = 0;
        while (true)
        {
            int read = await ReadBlockAsync(source, block, idleTimeout, cancellationToken);
            if (read == 0)
            {
                break;
            }

            await destination.WriteAsync(block.AsMemory(0, read), cancellationToken);
            total += read;
            progress?.Report(total);
        }

        await destination.FlushAsync(cancellationToken);
        return total;
    }

    /// <summary>
    /// Copies a download to standard output (<c>-o -</c>). A text body while standard output is a
    /// terminal (<paramref name="terminalText"/>) is made terminal-safe on the way: it is decoded as
    /// UTF-8 (characters split across blocks stay whole), every C0 and C1 control character other than a
    /// tab, a line feed and the carriage return of a CR LF pair becomes U+FFFD, and the text is encoded
    /// as UTF-8 again. A pipe or a file gets the bytes unchanged.
    /// </summary>
    /// <param name="source">The body.</param>
    /// <param name="standardOutput">Standard output as a byte stream; the caller disposes it.</param>
    /// <param name="thing">What the body is, for the failure text, for example <c>report</c> or <c>archive</c>.</param>
    /// <param name="terminalText">Whether the body is text and standard output is a terminal.</param>
    /// <param name="progress">Gets the number of bytes copied so far after every block, or <see langword="null"/>.</param>
    /// <param name="idleTimeout">How long the body may send nothing before the download stops.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <returns>The number of bytes of the body copied.</returns>
    /// <exception cref="CliException">
    /// The body stopped or broke off (<see cref="CopyStreamAsync"/>), or standard output could not be
    /// written (<see cref="StandardOutputFailed"/>); exit code <see cref="ExitCodes.ServerError"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<long> CopyToStandardOutputAsync(
        Stream source,
        Stream standardOutput,
        string thing,
        bool terminalText,
        IProgress<long>? progress,
        TimeSpan idleTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(standardOutput);
        ArgumentException.ThrowIfNullOrWhiteSpace(thing);
        EnsureIdleTimeout(idleTimeout);

        try
        {
            if (!terminalText)
            {
                return await CopyStreamAsync(source, standardOutput, progress, idleTimeout, cancellationToken);
            }

            await using TerminalTextStream safe = new(standardOutput);
            long copied = await CopyStreamAsync(source, safe, progress, idleTimeout, cancellationToken);
            await safe.CompleteAsync(cancellationToken);
            return copied;
        }
        catch (IOException ex)
        {
            // Reading the body turns its failures into CliExceptions, so what is left failed on writing.
            throw StandardOutputFailed(thing, ex);
        }
    }

    /// <summary>
    /// The failure for standard output that cannot be written, for example a closed pipe after
    /// <c>| head</c> or <c>Select-Object -First</c>: <c>Cannot write the &lt;thing&gt; to standard output:
    /// &lt;reason&gt;.</c> with the hint <c>Check that the program or file that receives the &lt;thing&gt;
    /// is still there.</c>
    /// </summary>
    /// <param name="thing">What was written, for example <c>report</c>, <c>archive</c> or <c>feed</c>.</param>
    /// <param name="cause">The failure.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.ServerError"/> and the cause inner.</returns>
    public static CliException StandardOutputFailed(string thing, IOException cause)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(thing);
        ArgumentNullException.ThrowIfNull(cause);

        string reason = TerminalText.Sanitize(cause.Message.Trim()).TrimEnd('.');
        return new CliException(
            "Cannot write the " + thing + " to standard output: " + reason + ".",
            ExitCodes.ServerError,
            "Check that the program or file that receives the " + thing + " is still there.",
            cause);
    }

    /// <summary>
    /// A file name a server suggested (<c>Content-Disposition</c>), when it is safe to save under in the
    /// current directory: only ASCII letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, 1 to 128 characters,
    /// not starting with a dot, not a Windows device name, and ending with the extension the command
    /// expects (ignoring case). A server can therefore never choose a name such as <c>git.cmd</c>.
    /// </summary>
    /// <param name="suggested">The suggested name, or <see langword="null"/>.</param>
    /// <param name="extension">The extension the command expects, with its dot, for example <c>.zip</c>.</param>
    /// <returns>The name as suggested, or <see langword="null"/> when it is not used.</returns>
    public static string? SafeFileName(string? suggested, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        if (string.IsNullOrEmpty(suggested) || suggested.Length > MaxSuggestedNameLength || suggested[0] == '.')
        {
            return null;
        }

        foreach (char c in suggested)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                return null;
            }
        }

        if (IsWindowsDeviceName(suggested) || !suggested.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return suggested;
    }

    /// <summary>
    /// A path for a command line in a hint: quoted when it holds white space, so the command still
    /// works when pasted into a shell, for example with a temporary directory under
    /// <c>C:\Users\Jana Novak</c>.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The path, quoted when needed.</returns>
    public static string CommandLinePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Any(char.IsWhiteSpace) ? "\"" + path + "\"" : path;
    }

    /// <summary>
    /// Whether a file name is a reserved device name on Windows (<c>con</c>, <c>prn</c>, <c>aux</c>,
    /// <c>nul</c>, <c>com0</c>–<c>com9</c>, <c>lpt0</c>–<c>lpt9</c>), with or without an extension,
    /// ignoring case. Such names are valid slugs, so a file name derived from a slug is checked first.
    /// </summary>
    /// <param name="fileName">The file name, for example <c>con.png</c>.</param>
    /// <returns><see langword="true"/> for a device name.</returns>
    public static bool IsWindowsDeviceName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        string baseName = DeviceBaseName(fileName);
        foreach (string device in DeviceNames)
        {
            if (string.Equals(baseName, device, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The part of a file name Windows compares with the device names: up to the first dot, without trailing spaces.</summary>
    /// <param name="fileName">The file name.</param>
    /// <returns>The base name.</returns>
    private static string DeviceBaseName(string fileName)
    {
        int dot = fileName.IndexOf('.', StringComparison.Ordinal);
        return (dot < 0 ? fileName : fileName[..dot]).TrimEnd(' ');
    }

    /// <summary>Decodes bytes by their byte order mark, otherwise as strict UTF-8.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <param name="path">The path as typed, or <c>-</c> for standard input, for the message.</param>
    /// <returns>The text without the mark.</returns>
    /// <exception cref="CliException">
    /// The bytes are not valid in their encoding: <c>The file &lt;path&gt; is not valid UTF-8. Save it
    /// as UTF-8.</c> (exit code <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    internal static string Decode(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(path);

        (Encoding encoding, int preamble, string name) = DetectEncoding(bytes);
        try
        {
            return encoding.GetString(bytes, preamble, bytes.Length - preamble);
        }
        catch (DecoderFallbackException ex)
        {
            string subject = string.Equals(path, StandardStream, StringComparison.Ordinal) ? "Standard input" : "The file " + path;
            throw new CliException(subject + " is not valid " + name + ". Save it as UTF-8.", ExitCodes.InvalidData, null, ex);
        }
    }

    /// <summary>Picks the encoding a byte order mark names, or strict UTF-8 without one.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The strict decoder, the length of the mark and the encoding's name for messages.</returns>
    private static (Encoding Encoding, int Preamble, string Name) DetectEncoding(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        if (span.StartsWith(Utf8Mark))
        {
            return (new UTF8Encoding(false, throwOnInvalidBytes: true), Utf8Mark.Length, "UTF-8");
        }

        // UTF-32 LE starts like UTF-16 LE, so it is tested first.
        if (span.StartsWith(Utf32LittleEndianMark))
        {
            return (new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true), Utf32LittleEndianMark.Length, "UTF-32");
        }

        if (span.StartsWith(Utf32BigEndianMark))
        {
            return (new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true), Utf32BigEndianMark.Length, "UTF-32");
        }

        if (span.StartsWith(Utf16LittleEndianMark))
        {
            return (new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true), Utf16LittleEndianMark.Length, "UTF-16");
        }

        if (span.StartsWith(Utf16BigEndianMark))
        {
            return (new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true), Utf16BigEndianMark.Length, "UTF-16");
        }

        return (new UTF8Encoding(false, throwOnInvalidBytes: true), 0, "UTF-8");
    }

    /// <summary>The UTF-8 byte order mark.</summary>
    private static ReadOnlySpan<byte> Utf8Mark => [0xEF, 0xBB, 0xBF];

    /// <summary>The UTF-16 little-endian byte order mark.</summary>
    private static ReadOnlySpan<byte> Utf16LittleEndianMark => [0xFF, 0xFE];

    /// <summary>The UTF-16 big-endian byte order mark.</summary>
    private static ReadOnlySpan<byte> Utf16BigEndianMark => [0xFE, 0xFF];

    /// <summary>The UTF-32 little-endian byte order mark.</summary>
    private static ReadOnlySpan<byte> Utf32LittleEndianMark => [0xFF, 0xFE, 0x00, 0x00];

    /// <summary>The UTF-32 big-endian byte order mark.</summary>
    private static ReadOnlySpan<byte> Utf32BigEndianMark => [0x00, 0x00, 0xFE, 0xFF];

    /// <summary>Reads standard input to the end, up to the size limit.</summary>
    /// <param name="stdin">Opens standard input.</param>
    /// <param name="maxBytes">The largest size accepted.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The bytes.</returns>
    private static async Task<byte[]> ReadStandardInputAsync(Func<Stream> stdin, long maxBytes, CancellationToken cancellationToken)
    {
        try
        {
            await using Stream stream = stdin();
            return await ReadLimitedAsync(stream, StandardStream, maxBytes, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException("Cannot read standard input: " + Reason(ex), ExitCodes.Usage, null, ex);
        }
    }

    /// <summary>Copies a stream into memory, stopping with a failure past the size limit.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="path">The path as typed, for the message.</param>
    /// <param name="maxBytes">The largest size accepted.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The bytes.</returns>
    private static async Task<byte[]> ReadLimitedAsync(Stream stream, string path, long maxBytes, CancellationToken cancellationToken)
    {
        using MemoryStream copy = new();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
        {
            if (copy.Length + read > maxBytes)
            {
                throw TooLarge(path, maxBytes);
            }

            copy.Write(chunk.AsSpan(0, read));
        }

        return copy.ToArray();
    }

    /// <summary>The failure for a file over the size limit.</summary>
    /// <param name="path">The path as typed, or <c>-</c>.</param>
    /// <param name="maxBytes">The limit in bytes.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    private static CliException TooLarge(string path, long maxBytes)
    {
        string size = ((decimal)maxBytes / Mebibyte).ToString("0.##", CultureInfo.InvariantCulture);
        string subject = string.Equals(path, StandardStream, StringComparison.Ordinal) ? "Standard input" : path;
        return new CliException(subject + " is larger than " + size + " MiB.", ExitCodes.InvalidData);
    }

    /// <summary>
    /// Refuses an empty or blank file name, for example <c>--rules-file "$RULES"</c> with the variable
    /// unset. Windows cannot name a file with spaces alone, and Unix shells rarely mean to.
    /// </summary>
    /// <param name="path">The path as typed.</param>
    /// <exception cref="CliException">The name is empty or blank (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static void EnsureNamed(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new CliException(EmptyNameMessage, ExitCodes.Usage);
        }
    }

    /// <summary>
    /// The checks of every write: the name is not empty, not a Windows device name (on Windows only) and
    /// not a directory, and an existing file may be replaced.
    /// </summary>
    /// <param name="path">The path as typed.</param>
    /// <param name="overwrite">Whether an existing file may be replaced (<c>--force</c>).</param>
    /// <returns>Whether the file exists (and <paramref name="overwrite"/> is on).</returns>
    /// <exception cref="CliException">A check failed (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static bool CheckWritable(string path, bool overwrite)
    {
        EnsureNamed(path);

        string fileName = Path.GetFileName(path);
        if (OperatingSystem.IsWindows() && IsWindowsDeviceName(fileName))
        {
            throw new CliException(
                "Cannot write " + path + ": " + DeviceBaseName(fileName) + " is a reserved device name on Windows.",
                ExitCodes.Usage);
        }

        if (Directory.Exists(path))
        {
            throw new CliException("Cannot write " + path + ": it is a directory.", ExitCodes.Usage);
        }

        bool exists = File.Exists(path);
        if (exists && !overwrite)
        {
            throw AlreadyExists(path);
        }

        return exists;
    }

    /// <summary>The failure for a file that exists and may not be replaced.</summary>
    /// <param name="path">The path as typed.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException AlreadyExists(string path) => new(path + AlreadyExistsText, ExitCodes.Usage);

    /// <summary>The reason of an I/O failure as the end of a sentence: the message with exactly one final period.</summary>
    /// <param name="ex">The failure.</param>
    /// <returns>The reason.</returns>
    private static string Reason(Exception ex) => ex.Message.Trim().TrimEnd('.') + ".";

    /// <summary>Deletes a leftover temporary file, ignoring failures.</summary>
    /// <param name="path">The file.</param>
    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // A leftover temporary file is harmless; the original error, if any, is what matters.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }

    /// <summary>Streams a download into its new temporary file and flushes it to disk.</summary>
    /// <param name="path">The target as typed, for the messages.</param>
    /// <param name="temporary">The temporary file, which must not exist yet.</param>
    /// <param name="source">The body.</param>
    /// <param name="progress">Gets the number of bytes written so far, or <see langword="null"/>.</param>
    /// <param name="idleTimeout">How long the body may send nothing.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The number of bytes written.</returns>
    /// <exception cref="CliException">
    /// The temporary file cannot be created or written (<see cref="CannotWrite"/>), or the body stopped
    /// or broke off (<see cref="CopyStreamAsync"/>).
    /// </exception>
    private static async Task<long> WriteTemporaryAsync(
        string path,
        string temporary,
        Stream source,
        IProgress<long>? progress,
        TimeSpan idleTimeout,
        CancellationToken cancellationToken)
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            // Every download stays the owner's alone: exports hold install ids, referrers and webhook
            // URLs. The umask can only narrow the mode, and the move keeps it.
            options.UnixCreateMode = PrivateFiles.OwnerFileMode;
        }

        try
        {
            await using FileStream stream = new(temporary, options);
            long written = await CopyStreamAsync(source, stream, progress, idleTimeout, cancellationToken);
            stream.Flush(flushToDisk: true);
            return written;
        }
        catch (Exception ex) when (IsFileFailure(ex))
        {
            // Failures of the body are CliExceptions by now, so this one is the file's.
            throw CannotWrite(path, ex);
        }
    }

    /// <summary>
    /// Moves a finished download into place; on Windows a sharing violation, as a virus scanner
    /// that briefly opens the target causes, is tried again up to <see cref="MoveRetries"/> times.
    /// </summary>
    /// <param name="temporary">The temporary file.</param>
    /// <param name="path">The target.</param>
    /// <param name="overwrite">Whether an existing target may be replaced.</param>
    /// <param name="cancellationToken">Cancels the waits between the attempts.</param>
    /// <returns>A task that completes when the file is in place.</returns>
    private static async Task MoveIntoPlaceAsync(string temporary, string path, bool overwrite, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite);
                return;
            }
            catch (Exception ex) when (attempt < MoveRetries && MayBeHeldOpen(ex, path))
            {
                await Task.Delay(MoveRetryDelay, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Whether a failed move on Windows may be caused by another program that holds the target open: a
    /// sharing or lock violation, or a refused access to a target that is not read-only (replacing a file
    /// by renaming over it reports a target in use that way).
    /// </summary>
    /// <param name="ex">The failure of the move.</param>
    /// <param name="path">The target.</param>
    /// <returns><see langword="true"/> on Windows when another attempt may succeed.</returns>
    private static bool MayBeHeldOpen(Exception ex, string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (ex is IOException io)
        {
            return IsSharingViolation(io);
        }

        if (ex is not UnauthorizedAccessException)
        {
            return false;
        }

        try
        {
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) == 0;
        }
        catch (Exception check) when (check is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads one block of a download, waiting at most <paramref name="idleTimeout"/> for it, and words
    /// the failures of the body.
    /// </summary>
    /// <param name="source">The body.</param>
    /// <param name="block">The buffer.</param>
    /// <param name="idleTimeout">How long the read may wait.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The number of bytes read; 0 at the end of the body.</returns>
    /// <exception cref="CliException">The body sent nothing for the idle timeout, or it broke off.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    private static async Task<int> ReadBlockAsync(Stream source, byte[] block, TimeSpan idleTimeout, CancellationToken cancellationToken)
    {
        using CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(idleTimeout);
        try
        {
            return await source.ReadAsync(block.AsMemory(), idle.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException)
        {
            // Ctrl+C wins over whatever the stream made of it.
            cancellationToken.ThrowIfCancellationRequested();
            if (idle.IsCancellationRequested)
            {
                throw new CliException(
                    "The download stopped: no data arrived for " + DurationArgument.Format(idleTimeout) + ".",
                    ExitCodes.ServerError,
                    RunAgainHint,
                    ex);
            }

            if (ex is OperationCanceledException)
            {
                throw;
            }

            // HttpIOException is an IOException: as AnonymousDownloader words it, a body that ends early.
            string reason = ex is HttpRequestException http ? KyberwareApiClient.DescribeFailure(http) : ConnectionClosed;
            throw new CliException("The download broke off: " + reason + ".", ExitCodes.ServerError, RunAgainHint, ex);
        }
    }

    /// <summary>Refuses an idle timeout that is neither positive nor infinite.</summary>
    /// <param name="idleTimeout">The idle timeout.</param>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is zero or negative, other than infinite.</exception>
    private static void EnsureIdleTimeout(TimeSpan idleTimeout)
    {
        if (idleTimeout <= TimeSpan.Zero && idleTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(idleTimeout), idleTimeout, "The idle timeout must be positive.");
        }
    }

    /// <summary>Whether a failure is one of the file system's: the target cannot be created, written or replaced.</summary>
    /// <param name="ex">The failure.</param>
    /// <returns><see langword="true"/> for an I/O, access, name or platform failure.</returns>
    private static bool IsFileFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    /// <summary>Whether an I/O failure on Windows is a sharing or lock violation: another handle holds the file.</summary>
    /// <param name="ex">The failure.</param>
    /// <returns><see langword="true"/> on Windows for the Win32 errors 32 and 33.</returns>
    private static bool IsSharingViolation(IOException ex) =>
        OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) is SharingViolation or LockViolation;

    /// <summary>The failure for a download that cannot be written to its file.</summary>
    /// <param name="path">The path as typed.</param>
    /// <param name="cause">The failure.</param>
    /// <returns>
    /// <c>Cannot write &lt;path&gt;: &lt;reason&gt;.</c> with <see cref="SaveElsewhereHint"/>, exit code
    /// <see cref="ExitCodes.Usage"/> and the cause inner.
    /// </returns>
    private static CliException CannotWrite(string path, Exception cause) =>
        new("Cannot write " + path + ": " + Reason(cause), ExitCodes.Usage, SaveElsewhereHint, cause);
}
