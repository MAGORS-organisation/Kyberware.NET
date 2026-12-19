namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>The scopes a sign-in asks for.</summary>
internal static class SignInScopes
{
    /// <summary>
    /// The server's scopes, and <c>offline_access</c> at the end when the identity provider lists it in
    /// <c>scopes_supported</c> and the server's scopes lack it: most identity providers issue a refresh token only
    /// with it.
    /// </summary>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="discovery">The identity provider's discovery document.</param>
    /// <returns>The scopes, in order; joined with one space for a request.</returns>
    public static IReadOnlyList<string> For(ServerSignIn server, OidcDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(discovery);

        bool offered = discovery.ScopesSupported?.Contains(OidcConstants.OfflineAccessScope, StringComparer.Ordinal) == true;
        if (!offered || server.Scopes.Contains(OidcConstants.OfflineAccessScope, StringComparer.Ordinal))
        {
            return server.Scopes;
        }

        return [.. server.Scopes, OidcConstants.OfflineAccessScope];
    }
}
