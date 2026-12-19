using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Keeps credentials in the Windows Credential Manager as generic credentials with the target
/// <c>Kyberware:&lt;entry&gt;</c> (for example <c>Kyberware:default</c> or <c>Kyberware:default.oidc</c>), the
/// user name <c>kyberware</c> and local-machine persistence. The secret is stored as UTF-8 bytes.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsCredentialStore : ICredentialStore
{
    /// <summary>The prefix of every target name.</summary>
    public const string TargetPrefix = "Kyberware:";

    /// <summary>The user name stored with every credential.</summary>
    public const string UserName = "kyberware";

    private const string FailureHint =
        CredentialStoreFactory.FileStoreHint;

    /// <inheritdoc />
    public string Name => "Windows Credential Manager";

    /// <summary>The target name of an entry's credential.</summary>
    /// <param name="profile">A valid entry: a profile name, or a profile name with a suffix.</param>
    /// <returns><c>Kyberware:&lt;entry&gt;</c>.</returns>
    public static string TargetFor(string profile) => TargetPrefix + profile;

    /// <summary>
    /// Whether the Credential Manager answers in this logon session. A service account or a remote
    /// session without a loaded profile has no credential set, and every write would fail.
    /// </summary>
    /// <returns><see langword="true"/> when reads and writes can work.</returns>
    public static bool IsAvailable()
    {
        try
        {
            // A valid entry never starts with '.', so the probe cannot touch a real credential.
            _ = Read(TargetPrefix + ".availability-probe");
            return true;
        }
        catch (CliException)
        {
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public Task SaveAsync(string profile, string secret, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        CredentialSecrets.EnsureValid(secret);
        cancellationToken.ThrowIfCancellationRequested();

        Write(profile, secret);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string?> ReadAsync(string profile, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(Read(TargetFor(profile)));
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        cancellationToken.ThrowIfCancellationRequested();

        if (NativeMethods.CredDelete(TargetFor(profile), NativeMethods.CredTypeGeneric, 0))
        {
            return Task.FromResult(true);
        }

        int error = Marshal.GetLastPInvokeError();
        if (error == NativeMethods.ErrorNotFound)
        {
            return Task.FromResult(false);
        }

        throw Failure("remove", error);
    }

    private static unsafe void Write(string profile, string secret)
    {
        byte[] blob = Encoding.UTF8.GetBytes(secret);
        try
        {
            if (blob.Length > NativeMethods.CredMaxCredentialBlobSize)
            {
                throw new CliException("The credential is too long for the Windows Credential Manager.", ExitCodes.Usage);
            }

            string target = TargetFor(profile);
            fixed (char* targetName = target)
            fixed (char* userName = UserName)
            fixed (byte* blobPointer = blob)
            {
                NativeCredential credential = new()
                {
                    Type = NativeMethods.CredTypeGeneric,
                    TargetName = targetName,
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = blobPointer,
                    Persist = NativeMethods.CredPersistLocalMachine,
                    UserName = userName,
                };

                if (!NativeMethods.CredWrite(&credential, 0))
                {
                    throw Failure("save", Marshal.GetLastPInvokeError());
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(blob);
        }
    }

    private static unsafe string? Read(string target)
    {
        if (!NativeMethods.CredRead(target, NativeMethods.CredTypeGeneric, 0, out nint buffer))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == NativeMethods.ErrorNotFound)
            {
                return null;
            }

            throw Failure("read", error);
        }

        try
        {
            NativeCredential* credential = (NativeCredential*)buffer;
            if (credential->CredentialBlob == null || credential->CredentialBlobSize == 0)
            {
                return null;
            }

            ReadOnlySpan<byte> blob = new(credential->CredentialBlob, checked((int)credential->CredentialBlobSize));
            return Encoding.UTF8.GetString(blob);
        }
        finally
        {
            NativeMethods.CredFree(buffer);
        }
    }

    private static CliException Failure(string action, int error) =>
        new(
            string.Create(
                CultureInfo.InvariantCulture,
                $"The Windows Credential Manager could not {action} the credential: {Marshal.GetPInvokeErrorMessage(error)} (error {error})."),
            ExitCodes.ServerError,
            FailureHint);
}
