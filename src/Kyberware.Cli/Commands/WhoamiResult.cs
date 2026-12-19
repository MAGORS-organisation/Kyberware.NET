using Kyberware.Cli.Configuration;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands;

/// <summary>What <c>kyberware whoami</c> prints in the JSON, YAML and CSV formats.</summary>
internal sealed record WhoamiResult
{
    /// <summary><see cref="IdentitySource"/> when the server listed the key.</summary>
    public const string FromServer = "server";

    /// <summary><see cref="IdentitySource"/> when the role and scopes were recorded in the profile.</summary>
    public const string Recorded = "recorded";

    /// <summary><see cref="IdentitySource"/> when neither the server nor the profile tells the role.</summary>
    public const string NotVisible = "not_visible";

    /// <summary>
    /// <see cref="IdentitySource"/> when the key list is visible but does not hold the key, for example
    /// because the key was revoked; <see cref="Role"/> and <see cref="Scopes"/> are then the values
    /// recorded at sign-in, if any.
    /// </summary>
    public const string NotListed = "not_listed";

    /// <summary><see cref="IdentitySource"/> of a single sign-on whose access token names the role.</summary>
    public const string FromToken = "token";

    /// <summary><see cref="IdentitySource"/> of a single sign-on whose access token names no role this CLI knows.</summary>
    public const string NotKnown = "not_known";

    /// <summary>The server address.</summary>
    public required string Server { get; init; }

    /// <summary>The profile in use.</summary>
    public required string Profile { get; init; }

    /// <summary>The workspace of the credential, or <see langword="null"/> when it may not read it.</summary>
    public TenantResponse? Workspace { get; init; }

    /// <summary>The public prefix of the key, or <see langword="null"/> when the credential is not an API key.</summary>
    public string? KeyPrefix { get; init; }

    /// <summary>The name of the key, when the server lists it to this key.</summary>
    public string? KeyName { get; init; }

    /// <summary>The role of the key or the sign-in, or <see langword="null"/> when it is not visible.</summary>
    public string? Role { get; init; }

    /// <summary>
    /// The scopes of the key; empty means the role alone decides (always for a single sign-on);
    /// <see langword="null"/> when not visible.
    /// </summary>
    public IReadOnlyList<string>? Scopes { get; init; }

    /// <summary>
    /// Where <see cref="Role"/> and <see cref="Scopes"/> come from: <c>server</c>, <c>recorded</c>,
    /// <c>not_listed</c> or <c>not_visible</c> for an API key; <c>token</c> or <c>not_known</c> for a single sign-on.
    /// </summary>
    public required string IdentitySource { get; init; }

    /// <summary>Where the credential came from: <c>KYBERWARE_API_KEY</c> or the name of a credential store.</summary>
    public required string CredentialSource { get; init; }

    /// <summary>How the profile signs in: <c>api_key</c> or <c>oidc</c>.</summary>
    public string SignIn { get; init; } = ProfileSettings.ApiKeySignIn;

    /// <summary>The account of a single sign-on, or <see langword="null"/> (left out).</summary>
    public string? Account { get; init; }

    /// <summary>The identity provider (issuer) of a single sign-on, or <see langword="null"/> (left out).</summary>
    public string? Issuer { get; init; }

    /// <summary>When the access token of a single sign-on expires, or <see langword="null"/> (left out) when not known.</summary>
    public DateTimeOffset? TokenExpiresAt { get; init; }

    /// <summary>
    /// Whether a single sign-on renews itself with a refresh token; <see langword="null"/> (left out) for an API key.
    /// </summary>
    public bool? Renews { get; init; }
}
