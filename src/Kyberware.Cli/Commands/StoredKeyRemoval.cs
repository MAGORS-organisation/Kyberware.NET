namespace Kyberware.Cli.Commands;

/// <summary>
/// What became of the entries under a profile's name when a command removed the profile's stored key or sign-in
/// (see <see cref="AuthCommands.RemoveOwnKeyAsync"/> and <see cref="Credentials.Oidc.OidcSessionStore.RemoveAsync"/>).
/// </summary>
internal enum StoredKeyRemoval
{
    /// <summary>The entries held the profile's own key or sign-in, which was removed.</summary>
    Removed,

    /// <summary>Nothing was stored under the profile's name.</summary>
    NotStored,

    /// <summary>
    /// An entry is stored under the profile's name, but the profile recorded no key prefix or sign-in, so nothing
    /// shows the entry is its own: it was left in place.
    /// </summary>
    NotRecorded,

    /// <summary>
    /// The entry holds a key with another prefix than the one the profile recorded, a value that is not an API key at
    /// all, or another sign-in than the one the profile recorded: it was left in place.
    /// </summary>
    DifferentKey,
}
