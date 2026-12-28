using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Kyberware.Domain.Contracts;

/// <summary>Body of <c>POST /api/v1/domains</c>.</summary>
public sealed record CreateDomainRequest
{
    /// <summary>
    /// The host of the short links, for example <c>link.customer.sk</c>. Each subdomain is a domain of its own.
    /// </summary>
    public required string Host { get; init; }

    /// <summary>
    /// Whether this is a default domain. The CLI client takes it when you do not name a domain. The control plane does
    /// not change a different default domain.
    /// </summary>
    [DefaultValue(false)]
    public bool IsDefault { get; init; }

    /// <summary>The consent mode of this domain. It can only be stricter than the consent mode of the tenant.</summary>
    public string? ConsentModeOverride { get; init; }

    /// <summary>
    /// The Open Graph metadata for the previews of the domain. A preview takes each member that the short link does not have
    /// from here.
    /// </summary>
    public OgMeta? DefaultOg { get; init; }
}

/// <summary>A domain and the state of its checks.</summary>
public sealed record DomainResponse
{
    /// <summary>Domain identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>Owning tenant.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>The host, in lower case.</summary>
    public required string Host { get; init; }

    /// <summary>Whether this is a default domain. The CLI client takes it when you do not name a domain.</summary>
    public required bool IsDefault { get; init; }

    /// <summary>Whether the short links of the domain work.</summary>
    public required bool IsActive { get; init; }

    /// <summary>The state of the certificate: <c>pending</c>, <c>ok</c>, <c>warning</c> or <c>failed</c>.</summary>
    public required string TlsStatus { get; init; }

    /// <summary>
    /// The state of the association file for iOS: <c>pending</c>, <c>ok</c>, <c>warning</c> or <c>failed</c>.
    /// </summary>
    public required string AasaStatus { get; init; }

    /// <summary>
    /// The state of the association file for Android: <c>pending</c>, <c>ok</c>, <c>warning</c> or <c>failed</c>.
    /// </summary>
    public required string AssetlinksStatus { get; init; }

    /// <summary>When the checks ran the last time.</summary>
    public DateTimeOffset? LastVerifiedAt { get; init; }

    /// <summary>The consent mode of this domain. Absent when the consent mode of the tenant applies.</summary>
    public string? ConsentModeOverride { get; init; }

    /// <summary>
    /// The Open Graph metadata for the previews of the domain. A preview takes each member that the short link does not have
    /// from here.
    /// </summary>
    public OgMeta DefaultOg { get; init; } = new();

    /// <summary>When a DNS TXT record proved the ownership of the host. Absent without such a proof.</summary>
    public DateTimeOffset? OwnershipVerifiedAt { get; init; }

    /// <summary>The name of the DNS TXT record that proves the ownership of the host.</summary>
    public string? OwnershipTxtHost { get; init; }

    /// <summary>The value of this record: <c>kyberware-verify=...</c>.</summary>
    public string? OwnershipTxtValue { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>The result of the checks of a domain.</summary>
public sealed record DomainVerificationResponse
{
    /// <summary>Domain that was checked.</summary>
    public required Guid DomainId { get; init; }

    /// <summary>Host that was checked.</summary>
    public required string Host { get; init; }

    /// <summary>Whether no check failed.</summary>
    public required bool Ok { get; init; }

    /// <summary>When the checks ran.</summary>
    public required DateTimeOffset CheckedAt { get; init; }

    /// <summary>The result of each check.</summary>
    public IReadOnlyList<VerificationCheckResult> Checks { get; init; } = [];

    /// <summary>A reminder for a person: a device can keep an old association file for up to seven days.</summary>
    public string? PropagationNotice { get; init; }
}

/// <summary>The result of one check.</summary>
public sealed record VerificationCheckResult
{
    /// <summary>What was checked: <c>dns</c>, <c>tls</c>, <c>aasa</c>, <c>assetlinks</c> or <c>ownership</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>Result: <c>ok</c>, <c>warning</c> or <c>failed</c>.</summary>
    public required string Status { get; init; }

    /// <summary>Codes for a program, for example <c>well_known.redirect</c>. Empty when the check found nothing.</summary>
    public IReadOnlyList<string> Codes { get; init; } = [];

    /// <summary>What to correct, as an English text for a person.</summary>
    public string? Detail { get; init; }
}

/// <summary>Body of <c>POST /api/v1/apps</c>.</summary>
public sealed record CreateAppRequest
{
    /// <summary>Platform: <c>ios</c> or <c>android</c>.</summary>
    public required string Platform { get; init; }

    /// <summary>
    /// Bundle identifier or package name, for example <c>sk.customer.app</c>, in the form that Apple or Google permits.
    /// </summary>
    public required string BundleId { get; init; }

    /// <summary>
    /// Apple team identifier: 10 letters and digits, for example <c>ABCDE12345</c>. Required on iOS. It is stored in capitals.
    /// </summary>
    public string? TeamId { get; init; }

    /// <summary>
    /// SHA-256 fingerprints of the signing certificates of an Android application. The association file
    /// (<c>assetlinks.json</c>) has them.
    /// </summary>
    [AllowNull]
    public IReadOnlyList<string> CertFingerprints { get; init => field = value ?? []; } = [];

    /// <summary>
    /// The SHA-256 fingerprints that the Play Console shows for the application. The association file has them too.
    /// When <c>cert_fingerprints</c> has a different one, <c>warnings</c> of the answer says it, because it can be the
    /// one of your upload certificate.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PlaySigningFingerprints { get; init; }

    /// <summary>Store identifier, for example <c>id123456789</c> or the package name.</summary>
    public string? StoreId { get; init; }

    /// <summary>The URL of the application in the store.</summary>
    public string? StoreUrl { get; init; }

    /// <summary>
    /// Custom URI scheme. Kyberware uses it only when no other way opens the application. Do not send secrets with it,
    /// because each application can claim the same scheme.
    /// </summary>
    public string? CustomScheme { get; init; }

    /// <summary>App Clip bundle identifier, for the association file. It has the form of a bundle identifier.</summary>
    public string? AppClipBundleId { get; init; }

    /// <summary>
    /// Domains this application is associated with. Each identifier must be a domain of the tenant. Otherwise the error has
    /// the place of the identifier, for example <c>domain_ids[1]</c>.
    /// </summary>
    [AllowNull]
    public IReadOnlyList<Guid> DomainIds { get; init => field = value ?? []; } = [];
}

/// <summary>An application.</summary>
public sealed record AppResponse
{
    /// <summary>Application identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>Owning tenant.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Platform.</summary>
    public required string Platform { get; init; }

    /// <summary>Bundle identifier or package name.</summary>
    public required string BundleId { get; init; }

    /// <summary>Apple team identifier.</summary>
    public string? TeamId { get; init; }

    /// <summary>Registered signing certificate fingerprints.</summary>
    public IReadOnlyList<string> CertFingerprints { get; init; } = [];

    /// <summary>The SHA-256 fingerprints from the Play Console. The association file has them too.</summary>
    public IReadOnlyList<string> PlaySigningFingerprints { get; init; } = [];

    /// <summary>Store identifier.</summary>
    public string? StoreId { get; init; }

    /// <summary>Store URL.</summary>
    public string? StoreUrl { get; init; }

    /// <summary>Custom URI scheme.</summary>
    public string? CustomScheme { get; init; }

    /// <summary>App Clip bundle identifier.</summary>
    public string? AppClipBundleId { get; init; }

    /// <summary>The domains whose association files have this application.</summary>
    public IReadOnlyList<Guid> DomainIds { get; init; } = [];

    /// <summary>
    /// What can go wrong although the application is registered, for example with the fingerprint of an upload
    /// certificate. Each item is an English text for a person.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}
