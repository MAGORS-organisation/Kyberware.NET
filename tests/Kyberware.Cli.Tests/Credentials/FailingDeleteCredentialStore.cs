using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Credentials;

/// <summary>
/// An in-memory store whose removals fail, as a locked keychain or a Secret Service without a session
/// bus does: saving and reading work, removing throws.
/// </summary>
internal sealed class FailingDeleteCredentialStore : ICredentialStore
{
    /// <summary>The sentence of the failure.</summary>
    public const string FailureMessage = "The test keyring could not remove the credential: it is locked.";

    /// <summary>The credentials it holds.</summary>
    public InMemoryCredentialStore Inner { get; } = new();

    /// <inheritdoc />
    public string Name => "Test keyring";

    /// <inheritdoc />
    public Task SaveAsync(string profile, string secret, CancellationToken cancellationToken) =>
        Inner.SaveAsync(profile, secret, cancellationToken);

    /// <inheritdoc />
    public Task<string?> ReadAsync(string profile, CancellationToken cancellationToken) =>
        Inner.ReadAsync(profile, cancellationToken);

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken) =>
        throw new CliException(FailureMessage, ExitCodes.ServerError, "Unlock the test keyring.");
}
