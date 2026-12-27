namespace Kyberware.Domain.Crypto;

/// <summary>A public key, for example for the <c>v2</c> signature of a webhook.</summary>
/// <remarks>
/// Only public material appears here. The post-quantum algorithms have no registered JWK
/// representation yet, which is why <see cref="PublicKey"/> exists next to the standard
/// <see cref="X"/>: rather than invent a curve name, the raw key is published in a clearly
/// non standard field that a strict JWK consumer will ignore.
/// </remarks>
public sealed record JsonWebKey
{
    /// <summary>The key identifier. A signature names it as <c>kid</c>.</summary>
    public required string Kid { get; init; }

    /// <summary>The key type, for example <c>OKP</c> for Ed25519.</summary>
    public required string Kty { get; init; }

    /// <summary>The algorithm of the key, for example <c>Ed25519</c>.</summary>
    public required string Alg { get; init; }

    /// <summary>The use of the key: <c>sig</c>, for signatures.</summary>
    public required string Use { get; init; }

    /// <summary>The curve, for example <c>Ed25519</c>. Absent for a key without a curve.</summary>
    public string? Crv { get; init; }

    /// <summary>The public key of a key with a curve, in base64url.</summary>
    public string? X { get; init; }

    /// <summary>The public key of a key without a curve, in base64url.</summary>
    public string? PublicKey { get; init; }

    /// <summary>
    /// When the key starts to sign, in UTC. The control plane publishes a key before this time, so that a receiver can
    /// read it in time.
    /// </summary>
    public DateTimeOffset? NotBefore { get; init; }

    /// <summary>After this time, in UTC, do not accept a signature of the key anymore.</summary>
    public DateTimeOffset? NotAfter { get; init; }
}
