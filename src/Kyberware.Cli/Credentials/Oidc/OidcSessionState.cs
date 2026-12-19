namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>What a credential store holds of a profile's sign-in.</summary>
internal enum OidcSessionState
{
    /// <summary>No head entry: nothing is stored.</summary>
    None,

    /// <summary>A whole session was read.</summary>
    Read,

    /// <summary>
    /// The entries cannot be read as a session: a head that does not parse, a missing chunk, a chunk of another
    /// generation (a torn write) or a length that does not match.
    /// </summary>
    Unreadable,
}
