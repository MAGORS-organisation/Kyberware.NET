using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// A proof key of a browser sign-in (RFC 7636): a random verifier the CLI keeps and sends only to the token
/// endpoint, and its <c>S256</c> challenge, which travels in the authorization address.
/// </summary>
/// <param name="Verifier">The verifier: 32 random bytes, base64url without padding (43 characters).</param>
/// <param name="Challenge">The challenge: base64url of the SHA-256 of the verifier, without padding.</param>
/// <remarks><see cref="ToString"/> leaves the verifier out.</remarks>
internal sealed record Pkce(string Verifier, string Challenge)
{
    /// <summary>The challenge method, the only one the CLI uses.</summary>
    public const string Method = "S256";

    /// <summary>Creates a new proof key.</summary>
    /// <returns>The proof key.</returns>
    public static Pkce Create()
    {
        string verifier = OidcRandom.Token();
        return new Pkce(verifier, ChallengeOf(verifier));
    }

    /// <summary>The <c>S256</c> challenge of a verifier.</summary>
    /// <param name="verifier">The verifier, ASCII.</param>
    /// <returns>base64url(SHA-256(ASCII(verifier))), without padding.</returns>
    public static string ChallengeOf(string verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    }

    /// <summary>Describes the proof key without its verifier.</summary>
    /// <returns>The method and the challenge.</returns>
    public override string ToString() => "Pkce { Method = " + Method + ", Challenge = " + Challenge + " }";
}
