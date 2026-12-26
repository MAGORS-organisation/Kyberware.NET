namespace Kyberware.Domain.Entities;

/// <summary>
/// One webhook signing key. Maps to <c>signing_keys</c>.
/// </summary>
/// <remarks>
/// The control plane replaces this key on a schedule, so it is in a table that each replica reads and not in the
/// configuration. One key signs. A key that stopped signing stays in the JWKS document until its window ends, so a
/// receiver can still check an older delivery. The token keys are not in this table: they come from the configuration or
/// from the secret of the service, and they do not rotate.
/// </remarks>
public class SigningKeyRecord
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>Owning tenant, or <see langword="null"/> for an instance wide key.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>Key identifier carried in every signature, so a verifier knows which key to use.</summary>
    public string Kid { get; set; } = string.Empty;

    /// <summary>Algorithm identifier, for example <c>Ed25519</c> or <c>Ed25519+MLDSA65</c>.</summary>
    public string Algorithm { get; set; } = string.Empty;

    /// <summary>Public key material, published through the JWKS endpoint.</summary>
    public byte[] PublicKey { get; set; } = [];

    /// <summary>
    /// Private key material, encrypted at rest. Only the control plane reads it, because only the control plane signs
    /// webhook deliveries.
    /// </summary>
    public byte[]? PrivateKeyEncrypted { get; set; }

    /// <summary>Purpose of the key. The control plane stores only <c>webhook</c>.</summary>
    public string Purpose { get; set; } = string.Empty;

    /// <summary>Start of the validity window. The current key signs from then on.</summary>
    public DateTimeOffset NotBefore { get; set; }

    /// <summary>End of the validity window. The JWKS document has the key until then.</summary>
    public DateTimeOffset? NotAfter { get; set; }

    /// <summary>Whether this is the key the signer currently uses. Exactly one per purpose.</summary>
    public bool IsCurrent { get; set; }

    /// <summary>Creation instant.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
