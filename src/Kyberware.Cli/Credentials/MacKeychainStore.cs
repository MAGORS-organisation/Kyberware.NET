using System.Runtime.Versioning;

using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Keeps credentials in the macOS login keychain as generic passwords with the service
/// <c>Kyberware</c> and the entry (the profile name, or for example <c>default.oidc</c>) as the account. It drives <c>/usr/bin/security -i</c> and
/// writes the commands to its standard input (see <see cref="KeychainCommandLine"/>), so the
/// credential never appears in a process argument.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacKeychainStore : ICredentialStore
{
    /// <summary>The keychain command-line tool.</summary>
    public const string SecurityPath = "/usr/bin/security";

    /// <summary>The service name of every item.</summary>
    public const string Service = "Kyberware";

    /// <summary>
    /// The exit status of <c>security</c> when the item does not exist: <c>errSecItemNotFound</c>
    /// (-25300) reduced to its low byte.
    /// </summary>
    public const int ItemNotFoundExitCode = 44;

    private const string FailureHint =
        "Unlock the login keychain, or " + CredentialStoreFactory.FileStoreAdvice;

    private static readonly string[] s_interactive = ["-i"];

    /// <inheritdoc />
    public string Name => "macOS Keychain";

    /// <summary>Whether the keychain tool exists on this computer.</summary>
    /// <returns><see langword="true"/> when <c>/usr/bin/security</c> exists.</returns>
    public static bool IsAvailable() => File.Exists(SecurityPath);

    /// <inheritdoc />
    public async Task SaveAsync(string profile, string secret, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        CredentialSecrets.EnsureValid(secret);
        if (!CredentialSecrets.IsPrintableAscii(secret))
        {
            // `security find-generic-password -w` prints such a password hex-encoded, so it would not read back.
            throw new CliException(
                "The credential contains characters the macOS Keychain tool cannot return unchanged.",
                ExitCodes.Usage,
                CredentialStoreFactory.FileStoreHint);
        }

        string command = KeychainCommandLine.AddGenericPassword(Service, profile, secret);
        if (command.Length > KeychainCommandLine.MaxLineLength)
        {
            throw new CliException("The credential is too long for the macOS Keychain tool.", ExitCodes.Usage);
        }

        CredentialProcessResult result = await RunAsync(command, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw Failure("save", result, secret);
        }
    }

    /// <inheritdoc />
    public async Task<string?> ReadAsync(string profile, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);

        CredentialProcessResult result = await RunAsync(
            KeychainCommandLine.FindGenericPassword(Service, profile),
            cancellationToken);
        if (result.ExitCode == ItemNotFoundExitCode)
        {
            return null;
        }

        if (result.ExitCode != 0)
        {
            throw Failure("read", result, null);
        }

        string secret = result.StandardOutput.TrimEnd('\r', '\n');
        return secret.Length == 0 ? null : secret;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);

        CredentialProcessResult result = await RunAsync(
            KeychainCommandLine.DeleteGenericPassword(Service, profile),
            cancellationToken);
        return result.ExitCode switch
        {
            0 => true,
            ItemNotFoundExitCode => false,
            _ => throw Failure("remove", result, null),
        };
    }

    private static Task<CredentialProcessResult> RunAsync(string command, CancellationToken cancellationToken) =>
        CredentialProcess.RunAsync(SecurityPath, s_interactive, command + "\n", cancellationToken);

    private static CliException Failure(string action, CredentialProcessResult result, string? secret) =>
        new($"The macOS Keychain could not {action} the credential: {result.ErrorSummary(secret)}", ExitCodes.ServerError, FailureHint);
}
