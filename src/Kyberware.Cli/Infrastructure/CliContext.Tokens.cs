using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Infrastructure;

/// <summary>The token source of a profile that signs in with single sign-on.</summary>
internal sealed partial class CliContext
{
    /// <summary>
    /// Creates the token source of a profile that signs in with single sign-on: always an
    /// <see cref="OidcTokenSource"/>, also for settings that are incomplete, so every failure of the sign-in is worded
    /// by the source when the first request asks it for a token. Nothing is read here: no credential store, no
    /// request.
    /// </summary>
    /// <param name="profileName">The profile name.</param>
    /// <param name="settings">The profile, whose <see cref="ProfileSettings.SignIn"/> is <see cref="ProfileSettings.OidcSignIn"/>.</param>
    /// <param name="server">The server the profile signed in to, the one the command talks to.</param>
    /// <param name="tokens">The source; <see langword="null"/> on entry, never <see langword="null"/> afterwards.</param>
    /// <remarks>
    /// The source gets the store the profile's <c>credential_store</c> names, and learns whether that keyring resolved
    /// to the fallback file in this session, where the sign-in cannot be. It never gets <see cref="Output"/>,
    /// <see cref="WriteVerbose"/> or a console: its lines travel through the callbacks of the client that calls it.
    /// </remarks>
    partial void CreateTokenSource(string profileName, ProfileSettings settings, Uri server, ref IAccessTokenSource? tokens)
    {
        // The source needs no server of its own: ResolveProfileAsync asks only for a profile on this server, and the
        // tokens go to it through the client.
        ArgumentNullException.ThrowIfNull(server);

        ICredentialStore store = CredentialStores(settings.CredentialStore);
        bool keyringUnreachable =
            string.Equals(settings.CredentialStore, CredentialStoreFactory.KeyringKind, StringComparison.OrdinalIgnoreCase)
            && store is FileCredentialStore { IsFallback: true };
        tokens = new OidcTokenSource(
            new OidcSessionStore(store, profileName),
            profileName,
            settings,
            keyringUnreachable,
            HttpClients(),
            Clock,
            Delay,
            Environment.ConfigDirectory);
    }
}
