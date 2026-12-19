using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Credentials;

/// <summary>Picks the credential store for a profile's <c>credential_store</c> setting.</summary>
internal static class CredentialStoreFactory
{
    /// <summary>The operating system's credential store, with a file fallback when there is none.</summary>
    public const string KeyringKind = "keyring";

    /// <summary>A <c>0600</c> file in the configuration directory.</summary>
    public const string FileKind = "file";

    /// <summary>
    /// The way out of a keyring that does not work, to follow a platform-specific first step such as
    /// "Unlock the login keychain, or ".
    /// </summary>
    public const string FileStoreAdvice =
        "run `kyberware login --credential-store file` to keep the key in a file instead, or set KYBERWARE_API_KEY.";

    /// <summary>The hint for a keyring that does not work, when there is no platform-specific first step.</summary>
    public const string FileStoreHint =
        "Run `kyberware login --credential-store file` to keep the key in a file instead, or set KYBERWARE_API_KEY.";

    /// <summary>Whether a <c>credential_store</c> setting names a store this version knows.</summary>
    /// <param name="kind">The setting.</param>
    /// <returns><see langword="true"/> for <c>keyring</c> or <c>file</c>, compared without regard to case.</returns>
    public static bool IsKnownKind(string? kind) =>
        string.Equals(kind, KeyringKind, StringComparison.OrdinalIgnoreCase)
        || string.Equals(kind, FileKind, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Creates the store for a kind. <c>keyring</c> picks the Windows Credential Manager, the macOS
    /// Keychain or the Secret Service (<c>secret-tool</c>) on Linux, and falls back to a
    /// <see cref="FileCredentialStore"/> with <see cref="FileCredentialStore.IsFallback"/> set when the
    /// operating system store is missing. <c>file</c> always uses the file store.
    /// </summary>
    /// <param name="environment">The environment: platform, configuration directory and <c>PATH</c>.</param>
    /// <param name="kind"><c>keyring</c> or <c>file</c>, compared without regard to case.</param>
    /// <returns>The store.</returns>
    /// <exception cref="CliException">The kind is unknown (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static ICredentialStore Create(CliEnvironment environment, string kind)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(kind);

        string directory = Path.Combine(environment.ConfigDirectory, FileCredentialStore.DirectoryName);

        if (string.Equals(kind, FileKind, StringComparison.OrdinalIgnoreCase))
        {
            return new FileCredentialStore(directory);
        }

        if (!string.Equals(kind, KeyringKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException(
                $"Unknown credential store '{kind}'. Use '{KeyringKind}' or '{FileKind}'.",
                ExitCodes.Usage,
                "Run `kyberware login --credential-store keyring` (or file) to set it again.");
        }

        return CreateOperatingSystemStore(environment) ?? new FileCredentialStore(directory, isFallback: true);
    }

    private static ICredentialStore? CreateOperatingSystemStore(CliEnvironment environment)
    {
        // Both conditions are needed: the first lets tests pick a platform, the second tells the
        // platform compatibility analyzer that the platform-specific store really runs on its platform.
        if (environment.Platform == OSPlatform.Windows && OperatingSystem.IsWindows())
        {
            return WindowsCredentialStore.IsAvailable() ? new WindowsCredentialStore() : null;
        }

        if (environment.Platform == OSPlatform.OSX && OperatingSystem.IsMacOS())
        {
            return MacKeychainStore.IsAvailable() ? new MacKeychainStore() : null;
        }

        if (environment.Platform == OSPlatform.Linux && OperatingSystem.IsLinux())
        {
            string? secretTool = SecretToolLocator.Find(environment);
            return secretTool is null ? null : new SecretToolStore(secretTool);
        }

        return null;
    }
}
