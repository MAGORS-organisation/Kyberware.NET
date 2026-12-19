using System.Text;

using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// A temporary directory only the current user can enter, for files such as the routing rules an
/// external editor opens. It is created atomically under a fresh random name (never an existing
/// directory), with mode <c>0700</c> on Unix and an owner-only access control list on Windows; its
/// files get mode <c>0600</c> or an owner-only list of their own. Disposing it deletes it, unless
/// <see cref="Keep"/> was called because it holds edits the user would otherwise lose.
/// </summary>
internal sealed class PrivateTempDirectory : IDisposable
{
    /// <summary>Whether the directory stays on dispose.</summary>
    private bool _kept;

    /// <summary>Wraps a directory that was just created.</summary>
    /// <param name="path">The full path of the directory.</param>
    private PrivateTempDirectory(string path)
    {
        Path = path;
    }

    /// <summary>The full path of the directory.</summary>
    public string Path { get; }

    /// <summary>
    /// Creates a new private directory under the system's temporary directory, the default of
    /// <see cref="CliServices.CreateTempDirectory"/>.
    /// </summary>
    /// <param name="prefix">The start of the directory name, for example <c>kyberware-edit-</c>.</param>
    /// <returns>The full path of the new directory.</returns>
    /// <remarks>
    /// <see cref="Directory.CreateTempSubdirectory(string)"/> creates the directory exclusively under a
    /// random name (with mode <c>0700</c> on Unix), so a directory planted in advance is never used.
    /// On Windows the owner-only access control list is applied right after.
    /// </remarks>
    public static string CreateUnderSystemTemp(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);

        DirectoryInfo directory = Directory.CreateTempSubdirectory(prefix);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                directory.SetAccessControl(PrivateFiles.OwnerOnlyDirectorySecurity());
            }
            else
            {
                File.SetUnixFileMode(directory.FullName, PrivateFiles.OwnerDirectoryMode);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // A directory that cannot be made private is not used, nor left behind.
            DeleteQuietly(directory.FullName);
            throw;
        }

        return directory.FullName;
    }

    /// <summary>Creates a private temporary directory through a creation function.</summary>
    /// <param name="create">Creates the directory and returns its path, normally <see cref="CliContext.CreateTempDirectory"/>.</param>
    /// <param name="prefix">The start of the directory name.</param>
    /// <returns>The directory; dispose it to delete it.</returns>
    /// <exception cref="CliException">
    /// The directory cannot be created or made private, for example because the temporary directory
    /// does not exist or is full (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static PrivateTempDirectory Create(Func<string, string> create, string prefix)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(prefix);

        string path;
        try
        {
            path = create(prefix);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new CliException(
                "Cannot create a private temporary directory: " + Reason(ex),
                ExitCodes.Usage,
                "Point TMPDIR, or TEMP on Windows, at a directory you can write to.",
                ex);
        }

        return new PrivateTempDirectory(System.IO.Path.GetFullPath(path));
    }

    /// <summary>
    /// Writes a text file into the directory, replacing an earlier one of the same name: UTF-8 without
    /// a byte order mark, line ends normalized to <c>\n</c>, readable by the owner only.
    /// </summary>
    /// <param name="name">The file name, without a directory part.</param>
    /// <param name="text">The text.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The full path of the file.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a plain file name.</exception>
    /// <exception cref="CliException">
    /// The file cannot be written, for example because the disk is full: <c>Cannot write &lt;path&gt;: &lt;reason&gt;.</c>
    /// (exit code <see cref="ExitCodes.Usage"/>). A file written before stays as it was.
    /// </exception>
    public async Task<string> WriteFileAsync(string name, string text, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(text);

        if (!string.Equals(System.IO.Path.GetFileName(name), name, StringComparison.Ordinal) || name is "." or "..")
        {
            throw new ArgumentException("The name must be a file name without a directory part.", nameof(name));
        }

        string path = System.IO.Path.Combine(Path, name);
        byte[] content = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text.ReplaceLineEndings("\n"));
        try
        {
            await PrivateFiles.WriteAtomicAsync(path, content, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new CliException("Cannot write " + path + ": " + Reason(ex), ExitCodes.Usage, null, ex);
        }

        return path;
    }

    /// <summary>Keeps the directory and its files when this object is disposed.</summary>
    public void Keep() => _kept = true;

    /// <summary>Deletes the directory and everything in it, unless <see cref="Keep"/> was called; failures are ignored.</summary>
    public void Dispose()
    {
        if (_kept)
        {
            return;
        }

        DeleteQuietly(Path);
    }

    /// <summary>The reason of a failure as the end of a sentence: the message with exactly one final period.</summary>
    /// <param name="ex">The failure.</param>
    /// <returns>The reason.</returns>
    private static string Reason(Exception ex) => ex.Message.Trim().TrimEnd('.') + ".";

    /// <summary>Deletes a directory and everything in it, ignoring failures.</summary>
    /// <param name="path">The directory.</param>
    private static void DeleteQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover private temporary directory is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }
}
