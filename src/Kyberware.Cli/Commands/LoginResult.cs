using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands;

/// <summary>
/// What <c>kyberware login</c> prints in the JSON, YAML and CSV formats, for an API key or a single sign-on: an API
/// key has a prefix and scopes, a single sign-on an account, an identity provider and whether it renews itself.
/// </summary>
internal sealed record LoginResult
{
    /// <summary>The profile that was signed in.</summary>
    public required string Profile { get; init; }

    /// <summary>The server address.</summary>
    public required string Server { get; init; }

    /// <summary>The workspace of the credential, or <see langword="null"/> when the key may not read it.</summary>
    public TenantResponse? Workspace { get; init; }

    /// <summary>The public prefix of the key, or <see langword="null"/> (left out) for a single sign-on.</summary>
    public string? KeyPrefix { get; init; }

    /// <summary>
    /// The role of the key, when the server shows it to this key; for a single sign-on the role of the access token's
    /// <c>kyberware_role</c> claim, when it names one.
    /// </summary>
    public string? Role { get; init; }

    /// <summary>
    /// The scopes of the key, when the server shows them to this key; empty means the role alone decides.
    /// <see langword="null"/> (left out) for a single sign-on.
    /// </summary>
    public IReadOnlyList<string>? Scopes { get; init; }

    /// <summary>How the profile signs in: <c>api_key</c> or <c>oidc</c>.</summary>
    public required string SignIn { get; init; }

    /// <summary>The account of a single sign-on, or <see langword="null"/> (left out).</summary>
    public string? Account { get; init; }

    /// <summary>The identity provider (issuer) of a single sign-on, or <see langword="null"/> (left out).</summary>
    public string? Issuer { get; init; }

    /// <summary>
    /// Where the credential is kept, for example <c>Windows Credential Manager</c>, or <c>KYBERWARE_API_KEY</c>
    /// when it came from the environment and was not stored.
    /// </summary>
    public required string CredentialSource { get; init; }

    /// <summary>Whether the credential was stored for later commands.</summary>
    public required bool CredentialStored { get; init; }

    /// <summary>Whether the profile is now the current profile.</summary>
    public required bool Current { get; init; }

    /// <summary>
    /// Whether a single sign-on renews itself with a refresh token; <see langword="null"/> (left out) for an API key.
    /// </summary>
    public bool? Renews { get; init; }
}
