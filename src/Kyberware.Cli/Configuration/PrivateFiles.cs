using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Kyberware.Cli.Configuration;

/// <summary>
/// Writes files that only the current user may read. On Unix files get mode <c>0600</c> and
/// directories mode <c>0700</c>. On Windows a directory gets a protected access control list with a
/// single entry that grants the current user full control, and every file is created with such a list
/// of its own, so it never depends on what the directory hands down at that moment. A directory the
/// CLI makes private is also taken over from another owner, who could otherwise change its list again.
/// </summary>
internal static class PrivateFiles
{
    /// <summary>Read and write for the owner only (<c>0600</c>).</summary>
    public const UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Read, write and search for the owner only (<c>0700</c>).</summary>
    public const UnixFileMode OwnerDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>Creates a directory that only the owner can enter.</summary>
    /// <param name="path">The directory.</param>
    /// <param name="restrictExisting">
    /// Whether to tighten the mode (on Windows the access control list) of a directory that already
    /// exists. Only for directories the CLI owns; a user-chosen configuration directory is left as it is.
    /// </param>
    public static void CreateDirectory(string path, bool restrictExisting)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (OperatingSystem.IsWindows())
        {
            CreateWindowsDirectory(path, restrictExisting);
            return;
        }

        bool existed = Directory.Exists(path);
        Directory.CreateDirectory(path, OwnerDirectoryMode);
        if (!existed || restrictExisting)
        {
            // The umask may have narrowed the creation mode; set it exactly.
            File.SetUnixFileMode(path, OwnerDirectoryMode);
        }
    }

    /// <summary>
    /// The access control list of a private directory on Windows: inheritance from the parent is cut,
    /// and the one entry grants the current user full control over the directory and everything in it.
    /// </summary>
    /// <returns>The security descriptor to apply.</returns>
    /// <exception cref="IOException">The current user has no security identifier.</exception>
    [SupportedOSPlatform("windows")]
    public static DirectorySecurity OwnerOnlyDirectorySecurity()
    {
        DirectorySecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            CurrentUser(),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        return security;
    }

    /// <summary>
    /// The access control list of a private file on Windows: inheritance from the directory is cut,
    /// and the one entry grants the current user full control.
    /// </summary>
    /// <returns>The security descriptor to create the file with.</returns>
    /// <exception cref="IOException">The current user has no security identifier.</exception>
    [SupportedOSPlatform("windows")]
    public static FileSecurity OwnerOnlyFileSecurity()
    {
        FileSecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(CurrentUser(), FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }

    /// <summary>The security identifier of the current Windows user.</summary>
    /// <returns>The identifier.</returns>
    /// <exception cref="IOException">The current user has no security identifier.</exception>
    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUser()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new IOException("The current Windows user has no security identifier.");
    }

    /// <summary>
    /// Creates a directory with <see cref="OwnerOnlyDirectorySecurity"/> from the start, or applies it
    /// to an existing directory when asked to, taking the directory over when another user owns it.
    /// </summary>
    /// <param name="path">The directory.</param>
    /// <param name="restrictExisting">Whether to apply the list to a directory that already exists.</param>
    /// <exception cref="UnauthorizedAccessException">
    /// Another user owns the directory and the current user may not take it over.
    /// </exception>
    [SupportedOSPlatform("windows")]
    private static void CreateWindowsDirectory(string path, bool restrictExisting)
    {
        DirectoryInfo directory = new(path);
        if (!directory.Exists)
        {
            // Created with the list in place, so no other user can open the directory in between.
            directory.Create(OwnerOnlyDirectorySecurity());
        }
        else if (restrictExisting)
        {
            // Files already inside inherit the new list. An owner keeps the right to change the list
            // whatever it says, so a directory another user created (for example under a shared
            // KYBERWARE_CONFIG_DIR) changes hands too; without the right to take it, this fails.
            DirectorySecurity security = OwnerOnlyDirectorySecurity();
            SecurityIdentifier user = CurrentUser();
            if (directory.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner
                || owner != user)
            {
                security.SetOwner(user);
            }

            directory.SetAccessControl(security);
        }
    }

    /// <summary>
    /// Creates a new file with <see cref="OwnerOnlyFileSecurity"/>, so another user who can still
    /// change the directory's list cannot slip an entry into the file in between.
    /// </summary>
    /// <param name="path">The file, which must not exist yet.</param>
    /// <returns>The stream to write the file with.</returns>
    [SupportedOSPlatform("windows")]
    private static FileStream CreateWindowsFile(string path) =>
        new FileInfo(path).Create(
            FileMode.CreateNew,
            FileSystemRights.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.None,
            OwnerOnlyFileSecurity());

    /// <summary>
    /// Replaces a file atomically: the content goes to a temporary file in the same directory, which
    /// is then moved over the target, so a reader never sees a half-written file.
    /// </summary>
    /// <param name="path">The target file. Its directory must exist.</param>
    /// <param name="content">The new content.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the file is in place.</returns>
    public static async Task WriteAtomicAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new ArgumentException("The path has no directory.", nameof(path));
        string temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Path.GetRandomFileName() + ".tmp");

        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerFileMode;
        }

        try
        {
            await using (FileStream stream = OperatingSystem.IsWindows() ? CreateWindowsFile(temporary) : new FileStream(temporary, options))
            {
                await stream.WriteAsync(content, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            DeleteQuietly(temporary);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerFileMode);
        }
    }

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
}
