namespace Kyberware.Cli.Credentials;

/// <summary>The kind of credential a command sends to the server.</summary>
internal enum CredentialKind
{
    /// <summary>No credential: the command is anonymous or not signed in.</summary>
    None,

    /// <summary>An API key, stored by <c>kyberware login</c> or taken from <c>KYBERWARE_API_KEY</c>.</summary>
    ApiKey,

    /// <summary>
    /// A sign-in token of single sign-on (OIDC), which an <see cref="IAccessTokenSource"/> hands out and renews.
    /// The caller has a role and no scopes.
    /// </summary>
    Token,
}
