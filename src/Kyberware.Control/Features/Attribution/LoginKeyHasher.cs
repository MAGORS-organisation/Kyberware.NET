using System.Security.Cryptography;
using System.Text;

using Kyberware.Crypto;

using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// Turns the account identifier an SDK reports after sign-in into the keyed hash that login
/// reconciliation compares (S2).
/// </summary>
/// <remarks>
/// <para>
/// The SDK already sends a hash rather than an account name — that is what
/// <see cref="Kyberware.Domain.Contracts.ResolveRequestDto.LoginKey"/> is — but a client-side hash is not
/// a control the server can rely on: the client chooses the algorithm, and an unkeyed hash of an
/// email address is reversible with a wordlist. Re-hashing here with a key that lives only in the
/// process means a database dump yields nothing linkable, and it means the login hint and the
/// request of the app agree on one representation.
/// </para>
/// <para>
/// The key is HKDF-derived from the configured master secret under its own label, so recovering it
/// tells an attacker nothing about the slug permutation, the click identifier MAC or the claim code
/// pepper.
/// </para>
/// </remarks>
public sealed class LoginKeyHasher
{
    /// <summary>Longest account hash that a request can have.</summary>
    internal const int MaxLoginKeyLength = 256;

    private static readonly byte[] Salt = "kyberware:crypto:hkdf:v1"u8.ToArray();
    private static readonly byte[] Info = "kyberware:attribution:login-key:v1"u8.ToArray();

    private readonly byte[] _key;

    /// <summary>
    /// Creates the hasher.
    /// </summary>
    /// <param name="options">The crypto options, which carry the master secret.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No master secret is configured.</exception>
    public LoginKeyHasher(IOptions<CryptoOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        string master = options.Value.MasterSecret;

        if (string.IsNullOrWhiteSpace(master))
        {
            throw new InvalidOperationException(
                "Kyberware:Crypto:MasterSecret must be configured before login reconciliation can run.");
        }

        byte[] ikm = Encoding.UTF8.GetBytes(master);

        try
        {
            _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, Salt, Info);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
        }
    }

    /// <summary>Hashes a login key.</summary>
    /// <param name="loginKey">The value reported by the SDK. Untrusted; trimmed but not otherwise
    /// interpreted.</param>
    /// <returns>The 32 byte keyed hash. Only a login hint keeps it: in <c>click_login_hints.login_key_hash</c>, and in the
    /// name of its key in Valkey.</returns>
    /// <exception cref="ArgumentException"><paramref name="loginKey"/> is empty.</exception>
    public byte[] Hash(string loginKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loginKey);

        byte[] message = Encoding.UTF8.GetBytes(loginKey.Trim());
        byte[] result = new byte[SHA256.HashSizeInBytes];

        HMACSHA256.HashData(_key, message, result);

        return result;
    }
}
