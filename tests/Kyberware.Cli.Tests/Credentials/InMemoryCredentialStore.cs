using System.Collections.Concurrent;

using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Keeps credentials in memory for the life of the object. For tests; nothing is persisted.
/// </summary>
internal sealed class InMemoryCredentialStore : ICredentialStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "In-memory store";

    /// <summary>The number of stored credentials.</summary>
    public int Count => _secrets.Count;

    /// <summary>Whether a credential is stored for an entry.</summary>
    /// <param name="profile">The entry: a profile name, or a profile name with a suffix.</param>
    /// <returns><see langword="true"/> when one is stored.</returns>
    public bool Contains(string profile) => _secrets.ContainsKey(profile);

    /// <inheritdoc />
    public Task SaveAsync(string profile, string secret, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        CredentialSecrets.EnsureValid(secret);
        cancellationToken.ThrowIfCancellationRequested();

        _secrets[profile] = secret;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string?> ReadAsync(string profile, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(_secrets.TryGetValue(profile, out string? secret) ? secret : null);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken)
    {
        ProfileNames.EnsureValidEntry(profile);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(_secrets.TryRemove(profile, out _));
    }
}
