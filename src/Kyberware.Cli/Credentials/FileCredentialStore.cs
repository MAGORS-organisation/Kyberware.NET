using System.Security.Cryptography;
using System.Text;

using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Keeps each credential in its own file, <c>&lt;config dir&gt;/credentials/&lt;entry&gt;</c>, for example
/// <c>credentials/default</c> or <c>credentials/default.oidc</c>. On Unix
/// the directory has mode <c>0700</c> and every file mode <c>0600</c>; on Windows the files live under
/// the user profile. Used when the profile asks for <c>file</c> and as the fallback when the operating
/// system has no keyring, in which case the caller warns the user (see <see cref="IsFallback"/>).
/// </summary>
internal sealed class FileCredentialStore : ICredentialStore
{
    /// <summary>The name of the directory under the configuration directory.</summary>
    public const string DirectoryName = "credentials";

    private const string FailureHint =
        "Check that the configuration directory is writable by you, or set KYBERWARE_CONFIG_DIR.";

    /// <summary>Creates the store.</summary>
    /// <param name="directoryPath">The directory that holds the credential files.</param>
    /// <param name="isFallback">Whether the store stands in for a missing operating system keyring.</param>
    public FileCredentialStore(string directoryPath, bool isFallback = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(directoryPath);
        DirectoryPath = directoryPath;
        IsFallback = isFallback;
    }

    /// <inheritdoc />
    public string Name => "credentials file";

    /// <summary>The directory that holds the credential files.</summary>
    public string DirectoryPath { get; }

    /// <summary>
    /// Whether the store stands in for a missing operating system keyring. The caller then tells the
    /// user that the credential is kept in a file.
    /// </summary>
    public bool IsFallback { get; }

    /// <summary>The file of an entry's credential.</summary>
    /// <param name="profile">A valid entry: a profile name, or a profile name with a suffix.</param>
    /// <returns>The full path of the file.</returns>
    public string PathFor(string profile)
    {
        ProfileNames.EnsureValidEntry(profile);
        return Path.Combine(DirectoryPath, profile);
    }

    /// <inheritdoc />
    public async Task SaveAsync(string profile, string secret, CancellationToken cancellationToken)
    {
        string path = PathFor(profile);
        CredentialSecrets.EnsureValid(secret);

        byte[] content = Encoding.UTF8.GetBytes(secret);
        try
        {
            PrivateFiles.CreateDirectory(DirectoryPath, restrictExisting: true);
            await PrivateFiles.WriteAtomicAsync(path, content, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"Cannot write the credential file {path}: {ex.Message}", ExitCodes.ServerError, FailureHint, ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    /// <inheritdoc />
    public async Task<string?> ReadAsync(string profile, CancellationToken cancellationToken)
    {
        string path = PathFor(profile);

        string secret;
        try
        {
            secret = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"Cannot read the credential file {path}: {ex.Message}", ExitCodes.ServerError, FailureHint, ex);
        }

        // Tolerate a line break added by hand.
        secret = secret.TrimEnd('\r', '\n');
        return secret.Length == 0 ? null : secret;
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken)
    {
        string path = PathFor(profile);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!File.Exists(path))
            {
                return Task.FromResult(false);
            }

            File.Delete(path);
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"Cannot remove the credential file {path}: {ex.Message}", ExitCodes.ServerError, FailureHint, ex);
        }
    }
}
