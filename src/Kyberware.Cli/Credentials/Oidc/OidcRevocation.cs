namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>What became of a sign-in at the identity provider when the CLI signed out of it (RFC 7009).</summary>
internal enum OidcRevocation
{
    /// <summary>The identity provider ended the sign-in.</summary>
    Revoked,

    /// <summary>The identity provider names no revocation endpoint.</summary>
    NotOffered,

    /// <summary>The revocation failed: no answer, an error or a timeout.</summary>
    Failed,

    /// <summary>The user pressed Ctrl+C during the revocation; the sign-out went on.</summary>
    Cancelled,

    /// <summary>No readable session of the profile was stored, so there was nothing to revoke.</summary>
    NothingToRevoke,
}
