using System.Text;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>The address a browser sign-in opens: the authorization request of the code flow with PKCE (RFC 6749, RFC 7636).</summary>
internal static class AuthorizationRequest
{
    /// <summary>
    /// Builds the authorization address: the authorization endpoint with its own query kept, then
    /// <c>response_type=code</c>, <c>client_id</c>, <c>redirect_uri</c>, <c>scope</c>, <c>state</c>,
    /// <c>code_challenge</c>, <c>code_challenge_method=S256</c>, <c>nonce</c> (only with <c>openid</c>) and
    /// <c>audience</c>, each value escaped. It never carries <c>resource</c>, <c>prompt</c> or <c>login_hint</c>, and
    /// no secret: the state, nonce and challenge are not secrets.
    /// </summary>
    /// <param name="discovery">The discovery document, with an authorization endpoint.</param>
    /// <param name="server">The server's single sign-on settings: client id and audience.</param>
    /// <param name="scopes">The scopes to ask for.</param>
    /// <param name="redirectUri">The loopback redirect address.</param>
    /// <param name="state">The state of this sign-in.</param>
    /// <param name="pkce">The proof key; only its challenge is sent.</param>
    /// <param name="nonce">The nonce, or <see langword="null"/>; sent only when the scopes hold <c>openid</c>.</param>
    /// <returns>The address.</returns>
    /// <exception cref="InvalidOperationException">The discovery document names no authorization endpoint.</exception>
    public static Uri Build(
        OidcDiscovery discovery,
        ServerSignIn server,
        IReadOnlyList<string> scopes,
        Uri redirectUri,
        string state,
        Pkce pkce,
        string? nonce)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(redirectUri);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(pkce);

        Uri endpoint = discovery.AuthorizationEndpoint
            ?? throw new InvalidOperationException("The identity provider names no authorization endpoint.");

        // The endpoint has no fragment (OidcDiscovery checks that), so a '?' can only start its query.
        string start = endpoint.AbsoluteUri.TrimEnd('?');
        StringBuilder address = new(start);
        char separator = start.Contains('?', StringComparison.Ordinal) ? '&' : '?';

        void Add(string name, string value)
        {
            address.Append(separator).Append(name).Append('=').Append(Uri.EscapeDataString(value));
            separator = '&';
        }

        Add("response_type", "code");
        Add("client_id", server.ClientId);
        Add("redirect_uri", redirectUri.AbsoluteUri);
        Add("scope", string.Join(' ', scopes));
        Add("state", state);
        Add("code_challenge", pkce.Challenge);
        Add("code_challenge_method", Pkce.Method);
        if (nonce is not null && scopes.Contains(OidcConstants.OpenIdScope, StringComparer.Ordinal))
        {
            Add("nonce", nonce);
        }

        Add("audience", server.Audience);
        return new Uri(address.ToString(), UriKind.Absolute);
    }
}
