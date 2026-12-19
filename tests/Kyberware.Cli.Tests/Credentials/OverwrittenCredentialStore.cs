using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Credentials;

/// <summary>
/// An in-memory keyring that another configuration directory writes to right after the next save, as
/// when two directories sign in to the same profile name at the same time: keyring entries are named
/// after the profile alone.
/// </summary>
internal sealed class OverwrittenCredentialStore : ICredentialStore
{
    /// <summary>The credentials it holds.</summary>
    public InMemoryCredentialStore Inner { get; } = new();

    /// <summary>The key the other directory stores right after the next save, or <see langword="null"/>.</summary>
    public string? NextOverwrite { get; set; }

    /// <inheritdoc />
    public string Name => "Test keyring";

    /// <inheritdoc />
    public async Task SaveAsync(string profile, string secret, CancellationToken cancellationToken)
    {
        await Inner.SaveAsync(profile, secret, cancellationToken);
        if (NextOverwrite is { } other)
        {
            NextOverwrite = null;
            await Inner.SaveAsync(profile, other, cancellationToken);
        }
    }

    /// <inheritdoc />
    public Task<string?> ReadAsync(string profile, CancellationToken cancellationToken) =>
        Inner.ReadAsync(profile, cancellationToken);

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken) =>
        Inner.DeleteAsync(profile, cancellationToken);
}
