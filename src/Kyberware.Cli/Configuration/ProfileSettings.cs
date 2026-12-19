using System.Text.Json.Serialization;

namespace Kyberware.Cli.Configuration;

/// <summary>
/// One named profile in <c>config.json</c>: the server it talks to, how it signs in and where its credential
/// lives. The credential itself, an API key or the tokens of single sign-on, is never part of the profile.
/// </summary>
internal sealed record ProfileSettings
{
    /// <summary>The <see cref="SignIn"/> of a profile that signs in with an API key.</summary>
    public const string ApiKeySignIn = "api_key";

    /// <summary>The <see cref="SignIn"/> of a profile that signs in with single sign-on (OIDC).</summary>
    public const string OidcSignIn = "oidc";

    /// <summary>The base URL of the Kyberware server, for example <c>https://go.example.com</c>.</summary>
    [JsonPropertyName("server")]
    public required string Server { get; init; }

    /// <summary>
    /// Where the credential is stored: <c>keyring</c> (the operating system's credential store, with a
    /// file fallback when there is none) or <c>file</c>.
    /// </summary>
    [JsonPropertyName("credential_store")]
    public string CredentialStore { get; init; } = "keyring";

    /// <summary>The public prefix of the stored API key (the middle field of the key), safe to show.</summary>
    [JsonPropertyName("key_prefix")]
    public string? KeyPrefix { get; init; }

    /// <summary>The role of the key, recorded when the CLI issued the key itself.</summary>
    [JsonPropertyName("role")]
    public string? Role { get; init; }

    /// <summary>The scopes of the key, recorded when the CLI issued the key itself.</summary>
    [JsonPropertyName("scopes")]
    public IReadOnlyList<string>? Scopes { get; init; }

    /// <summary>The slug of the workspace (tenant) the key belongs to, recorded at sign-in.</summary>
    [JsonPropertyName("workspace_slug")]
    public string? WorkspaceSlug { get; init; }

    /// <summary>
    /// How the profile signs in: <see cref="ApiKeySignIn"/> or <see cref="OidcSignIn"/>. Absent, as in every
    /// configuration written before single sign-on, means <see cref="ApiKeySignIn"/>, and an absent value is written
    /// back absent.
    /// </summary>
    [JsonPropertyName("sign_in")]
    public string? SignIn { get; init; }

    /// <summary>The single sign-on settings recorded at sign-in, for a profile with <see cref="OidcSignIn"/>.</summary>
    [JsonPropertyName("oidc")]
    public OidcSettings? Oidc { get; init; }
}
