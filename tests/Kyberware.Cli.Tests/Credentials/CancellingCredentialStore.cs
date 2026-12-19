using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Credentials;

/// <summary>
/// An in-memory keyring that the user interrupts with Ctrl+C while the command reads from it, as when a
/// keychain helper waits to be unlocked: the read cancels the run, then throws.
/// </summary>
internal sealed class CancellingCredentialStore : ICredentialStore
{
    /// <summary>The credentials it holds.</summary>
    public InMemoryCredentialStore Inner { get; } = new();

    /// <summary>The run that the next read cancels, or <see langword="null"/> for reads that work.</summary>
    public CancellationTokenSource? CancelOnRead { get; set; }

    /// <inheritdoc />
    public string Name => "Test keyring";

    /// <inheritdoc />
    public Task SaveAsync(string profile, string secret, CancellationToken cancellationToken) =>
        Inner.SaveAsync(profile, secret, cancellationToken);

    /// <inheritdoc />
    public Task<string?> ReadAsync(string profile, CancellationToken cancellationToken)
    {
        if (CancelOnRead is { } run)
        {
            CancelOnRead = null;
            run.Cancel();
        }

        return Inner.ReadAsync(profile, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken) =>
        Inner.DeleteAsync(profile, cancellationToken);
}
