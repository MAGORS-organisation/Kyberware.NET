namespace Kyberware.Domain.Contracts;

/// <summary>How a person signs in with single sign-on (OIDC).</summary>
public sealed class AuthConfigResponse
{
    /// <summary>Whether the installation has an identity provider (OpenID Connect).</summary>
    public bool OidcEnabled { get; set; }

    /// <summary>The URL of the identity provider. Absent without one.</summary>
    public string? Authority { get; set; }

    /// <summary>The client identifier for the sign-in with PKCE. Absent when the operator did not configure it.</summary>
    public string? ClientId { get; set; }

    /// <summary>The audience that an access token must have. Absent when the operator did not configure it.</summary>
    public string? Audience { get; set; }

    /// <summary>The OIDC scopes that a client requests at the sign-in.</summary>
    public IList<string> Scopes { get; set; } = [];
}
