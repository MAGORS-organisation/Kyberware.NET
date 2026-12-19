using System.Runtime.Versioning;

using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Keeps credentials in the freedesktop.org Secret Service (GNOME Keyring, KWallet and others)
/// through <c>secret-tool</c>, with the attributes <c>service=Kyberware</c> and
/// <c>profile=&lt;entry&gt;</c> (the profile name, or for example <c>default.oidc</c>). <c>secret-tool store</c> reads the credential from standard input,
/// so it never appears in a process argument.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class SecretToolStore : ICredentialStore
{
    /// <summary>The value of the <c>service</c> attribute.</summary>
    public const string Service = "Kyberware";

    private const string FailureHint =
        "Make sure a Secret Service keyring is running and unlocked, or " + CredentialStoreFactory.FileStoreAdvice;

    private readonly string _executablePath;

    /// <summary>Creates the store.</summary>
    /// <param name="executablePath">The full path of <c>secret-tool</c> (see <see cref="SecretToolLocator.Find"/>).</param>
    public SecretToolStore(string executablePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(executablePath);
        _executablePath = executablePath;
    }

    /// <inheritdoc />
    public string Name => "Secret Service (secret-tool)";

    /// <inheritdoc />
    public async Task SaveAsync(string profile, string secret, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        CredentialSecrets.EnsureValid(secret);

        string[] arguments = ["store", "--label=Kyberware CLI (" + profile + ")", "service", Service, "profile", profile];
        CredentialProcessResult result = await CredentialProcess.RunAsync(_executablePath, arguments, secret, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw Failure("save", result, secret);
        }
    }

    /// <inheritdoc />
    public async Task<string?> ReadAsync(string profile, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);

        string[] arguments = ["lookup", "service", Service, "profile", profile];
        CredentialProcessResult result = await CredentialProcess.RunAsync(_executablePath, arguments, null, cancellationToken);
        if (result.ExitCode != 0)
        {
            // secret-tool exits with 1 and prints nothing when no item matches; any message means a failure.
            if (string.IsNullOrWhiteSpace(result.StandardError))
            {
                return null;
            }

            throw Failure("read", result, null);
        }

        string secret = result.StandardOutput.TrimEnd('\r', '\n');
        return secret.Length == 0 ? null : secret;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken)
    {
        // `secret-tool clear` succeeds whether or not an item matched, so look first.
        string? existing = await ReadAsync(profile, cancellationToken);
        if (existing is null)
        {
            return false;
        }

        string[] arguments = ["clear", "service", Service, "profile", profile];
        CredentialProcessResult result = await CredentialProcess.RunAsync(_executablePath, arguments, null, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw Failure("remove", result, null);
        }

        return true;
    }

    private static CliException Failure(string action, CredentialProcessResult result, string? secret) =>
        new(
            $"The Secret Service could not {action} the credential: {result.ErrorSummary(secret)}",
            ExitCodes.ServerError,
            FailureHint);
}
