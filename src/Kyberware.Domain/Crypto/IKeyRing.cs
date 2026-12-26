namespace Kyberware.Domain.Crypto;

/// <summary>
/// Holds the token keys of a service: the one that signs, and each one that still verifies.
/// </summary>
/// <remarks>
/// The token keys do not rotate. They come from <c>Kyberware:Crypto:Keys</c>, or from the master secret of the service.
/// The webhook signing keys rotate, and they are not in this ring.
/// </remarks>
public interface IKeyRing
{
    /// <summary>The signer to use. Exactly one algorithm and one key.</summary>
    ISigner CurrentSigner { get; }

    /// <summary>The verifier, which accepts each configured key inside its window, not only the signer's.</summary>
    IVerifier Verifier { get; }

    /// <summary>Builds the public key set for publication.</summary>
    /// <returns>The JWKS document, from the same keys that the verifier accepts.</returns>
    JwksDocument GetJwks();
}
