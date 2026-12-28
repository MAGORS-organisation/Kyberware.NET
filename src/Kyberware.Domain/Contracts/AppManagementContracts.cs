namespace Kyberware.Domain.Contracts;

/// <summary>
/// Body of <c>PATCH /api/v1/apps/{id}</c>. An absent member does not change, <c>null</c> clears the member, and another
/// value replaces it. A list is replaced as a whole.
/// </summary>
/// <remarks>
/// Neither the platform nor the bundle identifier can be edited. Both are part of the identity an
/// association file publishes, and changing one in place would leave every device that has already
/// cached the file pointing at an application that no longer claims the host.
/// </remarks>
public sealed record UpdateAppRequest
{
    /// <summary>
    /// Apple team identifier: 10 letters and digits, for example <c>ABCDE12345</c>. An iOS application cannot be without it. It is
    /// stored in capitals.
    /// </summary>
    public Change<string?> TeamId { get; init; }

    /// <summary>
    /// SHA-256 fingerprints of the signing certificates of an Android application. The association file
    /// (<c>assetlinks.json</c>) has them.
    /// </summary>
    public Change<IReadOnlyList<string>?> CertFingerprints { get; init; }

    /// <summary>
    /// The SHA-256 fingerprints that the Play Console shows for the application. The association file has them too.
    /// When <c>cert_fingerprints</c> has a different one, <c>warnings</c> of the answer says it, because it can be the
    /// one of your upload certificate.
    /// </summary>
    public Change<IReadOnlyList<string>?> PlaySigningFingerprints { get; init; }

    /// <summary>Store identifier, for example <c>id123456789</c> or the package name.</summary>
    public Change<string?> StoreId { get; init; }

    /// <summary>The URL of the application in the store.</summary>
    public Change<string?> StoreUrl { get; init; }

    /// <summary>
    /// Custom URI scheme. Kyberware uses it only when no other way opens the application. Do not send secrets with it,
    /// because each application can claim the same scheme.
    /// </summary>
    public Change<string?> CustomScheme { get; init; }

    /// <summary>App Clip bundle identifier, for the association file. It has the form of a bundle identifier.</summary>
    public Change<string?> AppClipBundleId { get; init; }

    /// <summary>
    /// The domains whose association files have this application. Each identifier must be a domain of the tenant.
    /// Otherwise nothing changes, and the error has the place of the identifier, for example <c>domain_ids[1]</c>.
    /// </summary>
    public Change<IReadOnlyList<Guid>?> DomainIds { get; init; }
}

/// <summary>A new SDK key. Only this answer has its secret.</summary>
/// <remarks>
/// The secret appears here and nowhere else, exactly as for a control-plane key. Unlike one, this
/// key ships inside an APK or IPA and must be assumed extractable, which is why the scheme it
/// authenticates carries a policy that reaches only the two SDK ingestion routes and can never write
/// configuration.
/// </remarks>
public sealed record SdkKeyCreatedResponse
{
    /// <summary>Key identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>The application of the key.</summary>
    public required Guid AppId { get; init; }

    /// <summary>The secret. An SDK sends it in the header <c>X-Kyberware-Sdk-Key</c>.</summary>
    public required string Secret { get; init; }

    /// <summary>The part of the key that is not secret. It identifies the key in a list and in a log.</summary>
    public required string Prefix { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>An SDK key, without its secret.</summary>
public sealed record SdkKeyResponse
{
    /// <summary>Key identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>The application of the key.</summary>
    public required Guid AppId { get; init; }

    /// <summary>The part of the key that is not secret.</summary>
    public required string Prefix { get; init; }

    /// <summary>Whether the key works. A revoked key does not.</summary>
    public required bool IsActive { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}
