namespace Kyberware.Cli.Credentials;

/// <summary>
/// Stores one credential per entry: the API key of a profile under the profile name, and further secrets of the
/// profile, such as the tokens of single sign-on, under entries named
/// <see cref="Kyberware.Cli.Configuration.ProfileNames.Entry"/>. Implementations never put the secret in process
/// arguments, logs, exception messages or <see cref="object.ToString"/>.
/// </summary>
internal interface ICredentialStore
{
    /// <summary>The store's name as shown to the user, for example <c>Windows Credential Manager</c>.</summary>
    string Name { get; }

    /// <summary>Stores the credential of an entry, replacing any earlier one.</summary>
    /// <param name="profile">
    /// A valid entry: a profile name, or a profile name with a suffix (see
    /// <see cref="Kyberware.Cli.Configuration.ProfileNames.IsValidEntry"/>).
    /// </param>
    /// <param name="secret">The credential.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes when the credential is stored.</returns>
    /// <exception cref="CliException">The store refused or failed.</exception>
    Task SaveAsync(string profile, string secret, CancellationToken cancellationToken);

    /// <summary>Reads the credential of an entry.</summary>
    /// <param name="profile">A valid entry: a profile name, or a profile name with a suffix.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The credential, or <see langword="null"/> when none is stored.</returns>
    /// <exception cref="CliException">The store failed.</exception>
    Task<string?> ReadAsync(string profile, CancellationToken cancellationToken);

    /// <summary>Removes the credential of an entry.</summary>
    /// <param name="profile">A valid entry: a profile name, or a profile name with a suffix.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="true"/> when a credential was removed; <see langword="false"/> when none was stored.</returns>
    /// <exception cref="CliException">The store failed.</exception>
    /// <remarks>
    /// Removes whatever is stored under the name. Operating system keyring entries are named after the
    /// profile (and a suffix) alone and shared by every configuration directory of the user, so commands
    /// remove a profile's key through <see cref="Commands.AuthCommands.RemoveOwnKeyAsync"/>, which checks
    /// the key's prefix first.
    /// </remarks>
    Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken);
}
