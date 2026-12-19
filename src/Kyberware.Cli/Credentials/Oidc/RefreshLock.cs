using System.Diagnostics.CodeAnalysis;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Lets one command at a time, across processes, write a profile's sign-in: a renewal, the storing of a new sign-in,
/// or a sign-out. Refresh tokens may be rotated, so two renewals with the same refresh token would end the session.
/// </summary>
/// <remarks>
/// The lock is the file <c>&lt;config directory&gt;/locks/&lt;profile&gt;.oidc.lock</c>, opened with
/// <see cref="FileShare.None"/>: an exclusive lock of the operating system on Windows, <c>flock</c> on Unix. The file is
/// never deleted, because deleting a lock file races with the commands that wait for it.
/// </remarks>
internal sealed class RefreshLock : IDisposable
{
    /// <summary>The name of the folder of the lock files, in the configuration directory.</summary>
    public const string DirectoryName = "locks";

    /// <summary>The open lock file.</summary>
    private readonly FileStream _file;

    /// <summary>Creates the lock over the open file.</summary>
    /// <param name="file">The lock file, opened without sharing.</param>
    private RefreshLock(FileStream file)
    {
        _file = file;
    }

    /// <summary>
    /// Takes the lock of a profile, waiting <see cref="OidcConstants.RefreshLockPoll"/> between attempts, at most
    /// <see cref="OidcConstants.RefreshLockPolls"/> times.
    /// </summary>
    /// <param name="configDirectory">The configuration directory.</param>
    /// <param name="profile">A valid profile name.</param>
    /// <param name="delay">Waits between two attempts.</param>
    /// <param name="cancellationToken">Cancels the waits.</param>
    /// <returns>The lock, which the caller disposes to release it.</returns>
    /// <exception cref="CliException">
    /// Another command held the lock for 2 minutes, or the lock file cannot be created (exit code
    /// <see cref="ExitCodes.ServerError"/>).
    /// </exception>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The open file belongs to the returned lock, which closes it when it is disposed.")]
    public static async Task<RefreshLock> AcquireAsync(
        string configDirectory,
        string profile,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(configDirectory);
        ArgumentNullException.ThrowIfNull(delay);
        ProfileNames.EnsureValid(profile);

        string directory = Path.Combine(configDirectory, DirectoryName);
        string path = Path.Combine(directory, profile + ".oidc.lock");
        try
        {
            PrivateFiles.CreateDirectory(directory, restrictExisting: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw CannotCreate(path, ex);
        }

        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                FileStream file = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new RefreshLock(file);
            }
            catch (IOException ex)
            {
                if (attempt >= OidcConstants.RefreshLockPolls)
                {
                    throw new CliException(
                        "Another kyberware command is renewing the sign-in of profile " + profile
                            + " and did not finish within 2 minutes.",
                        ExitCodes.ServerError,
                        "Try again.",
                        ex);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw CannotCreate(path, ex);
            }

            await delay(OidcConstants.RefreshLockPoll, cancellationToken);
        }
    }

    /// <summary>Releases the lock; the file stays.</summary>
    public void Dispose() => _file.Dispose();

    /// <summary>The failure for a lock folder that cannot be created.</summary>
    /// <param name="path">The lock file.</param>
    /// <param name="cause">The failure.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.ServerError"/>).</returns>
    private static CliException CannotCreate(string path, Exception cause) =>
        new(
            "Cannot create the lock file " + path + ": " + TerminalText.Sanitize(cause.Message).TrimEnd().TrimEnd('.') + ".",
            ExitCodes.ServerError,
            "Check that the configuration directory is writable by you, or set KYBERWARE_CONFIG_DIR.",
            cause);
}
