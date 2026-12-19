using System.Text.Json;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Checks that an ID token belongs to this sign-in: its issuer, its audience and, in a browser sign-in, its nonce.
/// Its signature is not checked: the token comes straight from the token endpoint over TLS (OIDC Core 3.1.3.7, item
/// 6). The ID token is never stored or sent.
/// </summary>
internal static class IdTokenCheck
{
    /// <summary>Checks an ID token.</summary>
    /// <param name="idToken">The ID token from the token endpoint.</param>
    /// <param name="issuer">The issuer of the discovery document, which <c>iss</c> must equal (ordinal).</param>
    /// <param name="clientId">The client id, which <c>aud</c> (a string or an array) must contain.</param>
    /// <param name="nonce">The nonce the sign-in sent, which <c>nonce</c> must equal; <see langword="null"/> to skip.</param>
    /// <returns>The payload of the ID token.</returns>
    /// <exception cref="CliException">The ID token does not belong to this sign-in (exit code <see cref="ExitCodes.InvalidData"/>).</exception>
    public static JsonElement Verify(string idToken, string issuer, string clientId, string? nonce)
    {
        ArgumentNullException.ThrowIfNull(idToken);
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(clientId);

        bool valid = JwtPayload.TryRead(idToken, out JsonElement payload)
            && string.Equals(OidcJson.String(payload, "iss"), issuer, StringComparison.Ordinal)
            && JwtPayload.Audiences(payload).Contains(clientId, StringComparer.Ordinal)
            && (nonce is null || string.Equals(OidcJson.String(payload, "nonce"), nonce, StringComparison.Ordinal));
        if (!valid)
        {
            throw new CliException(
                "The identity provider's ID token does not belong to this sign-in.",
                ExitCodes.InvalidData,
                OidcText.RepeatsHint);
        }

        return payload;
    }
}
