namespace Kyberware.Cli.Commands;

/// <summary>One row of <c>kyberware profile list</c>.</summary>
internal sealed record ProfileSummary
{
    /// <summary>The profile name.</summary>
    public required string Name { get; init; }

    /// <summary>The server address.</summary>
    public required string Server { get; init; }

    /// <summary>The slug of the workspace recorded at sign-in, if any.</summary>
    public string? WorkspaceSlug { get; init; }

    /// <summary>The public prefix of the stored key, if any.</summary>
    public string? KeyPrefix { get; init; }

    /// <summary>Where the key or sign-in is kept: <c>keyring</c> or <c>file</c>.</summary>
    public required string CredentialStore { get; init; }

    /// <summary>Whether this is the current profile.</summary>
    public required bool Current { get; init; }

    /// <summary>How the profile signs in: <c>api_key</c> or <c>oidc</c>.</summary>
    public required string SignIn { get; init; }

    /// <summary>The account of a single sign-on as <c>config.json</c> records it, or <see langword="null"/> (left out).</summary>
    public string? Account { get; init; }

    /// <summary>
    /// Whether <c>config.json</c> records a credential for the profile: a key prefix, or the session of a single
    /// sign-on. The credential store is not read.
    /// </summary>
    public required bool SignedIn { get; init; }
}
