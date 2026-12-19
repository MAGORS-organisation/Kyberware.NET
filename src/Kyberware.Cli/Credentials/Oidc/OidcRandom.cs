using System.Buffers.Text;
using System.Security.Cryptography;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>Random values of a sign-in, from the operating system's cryptographic random number generator.</summary>
internal static class OidcRandom
{
    /// <summary>A random token, such as a <c>state</c>, a <c>nonce</c> or a PKCE verifier: base64url without padding.</summary>
    /// <param name="bytes">How many random bytes it carries; 32 (43 characters) unless said otherwise.</param>
    /// <returns>The token.</returns>
    public static string Token(int bytes = 32)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        byte[] random = RandomNumberGenerator.GetBytes(bytes);
        try
        {
            return Base64Url.EncodeToString(random);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(random);
        }
    }

    /// <summary>Random lower-case hexadecimal digits, such as a session id or a generation.</summary>
    /// <param name="length">How many digits.</param>
    /// <returns>The digits.</returns>
    public static string Hex(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        return RandomNumberGenerator.GetHexString(length, lowercase: true);
    }
}
