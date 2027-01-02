using System.Text.Json.Serialization;

namespace Kyberware.Cli.Configuration;

/// <summary>
/// The single sign-on (OIDC) settings of a profile in <c>config.json</c>, recorded when <c>kyberware login</c>
/// signed in. They hold no token: the tokens live in the profile's credential store. Every member is optional, so
/// a file edited by hand never fails to load because of them.
/// </summary>
internal sealed record OidcSettings
{
    /// <summary>The issuer the identity provider's discovery document named at sign-in.</summary>
    [JsonPropertyName("issuer")]
    public string? Issuer { get; init; }

    /// <summary>The client id of the CLI at the identity provider, at sign-in.</summary>
    [JsonPropertyName("client_id")]
    public string? ClientId { get; init; }

    /// <summary>The audience of the server's tokens at sign-in. A renewed token must have it.</summary>
    [JsonPropertyName("audience")]
    public string? Audience { get; init; }

    /// <summary>
    /// <see langword="true"/> when the user accepted <see cref="Audience"/> for this server, issuer and client. Absent
    /// when the audience is the address of the server, and in a configuration that an older CLI client wrote.
    /// </summary>
    [JsonPropertyName("audience_accepted")]
    public bool? AudienceAccepted { get; init; }

    /// <summary>The scopes the sign-in requested.</summary>
    [JsonPropertyName("scopes")]
    public IReadOnlyList<string>? Scopes { get; init; }

    /// <summary>The absolute address of the identity provider's token endpoint, for renewals.</summary>
    [JsonPropertyName("token_endpoint")]
    public string? TokenEndpoint { get; init; }

    /// <summary>The absolute address of the identity provider's revocation endpoint, or absent when it has none.</summary>
    [JsonPropertyName("revocation_endpoint")]
    public string? RevocationEndpoint { get; init; }

    /// <summary>The port of the loopback redirect that <c>--port</c> chose, remembered for the next sign-in.</summary>
    [JsonPropertyName("redirect_port")]
    public int? RedirectPort { get; init; }

    /// <summary>
    /// The id of the stored session, 16 lower-case hexadecimal digits, which the credential store entries carry;
    /// absent when the profile is signed out.
    /// </summary>
    [JsonPropertyName("session_id")]
    public string? SessionId { get; init; }

    /// <summary>The display name of the account that signed in.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The time of the last sign-in.</summary>
    [JsonPropertyName("signed_in_at")]
    public DateTimeOffset? SignedInAt { get; init; }
}
