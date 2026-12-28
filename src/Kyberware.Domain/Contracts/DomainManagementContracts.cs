namespace Kyberware.Domain.Contracts;

/// <summary>
/// Body of <c>PATCH /api/v1/domains/{id}</c>. An absent member does not change, <c>null</c> clears the member, and another
/// value replaces it. An object is replaced as a whole.
/// </summary>
/// <remarks>
/// The host is deliberately absent. Renaming a domain would silently break every short URL already
/// in circulation on the old host, so a move is register-and-retire, not an edit — which is also the
/// only sequence in which the association files on both hosts stay correct throughout.
/// </remarks>
public sealed record UpdateDomainRequest
{
    /// <summary>
    /// Whether this is a default domain. The CLI client takes it when you do not name a domain. The control plane does
    /// not change a different default domain.
    /// </summary>
    public Change<bool> IsDefault { get; init; }

    /// <summary>Whether the short links of the domain work.</summary>
    public Change<bool> IsActive { get; init; }

    /// <summary>
    /// The consent mode of this domain: <c>off</c>, <c>aggregate_only</c> or <c>full</c>. It can only be stricter than
    /// the consent mode of the tenant. With <c>null</c>, the consent mode of the tenant applies.
    /// </summary>
    public Change<string?> ConsentModeOverride { get; init; }

    /// <summary>
    /// The Open Graph metadata for the previews of the domain. A preview takes each member that the short link does not have
    /// from here.
    /// </summary>
    public Change<OgMeta?> DefaultOg { get; init; }
}

/// <summary>The result of one check of a domain.</summary>
public sealed record DomainVerificationRecord
{
    /// <summary>What was checked: <c>dns</c>, <c>tls</c>, <c>aasa</c> or <c>assetlinks</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>Outcome: <c>ok</c>, <c>warning</c> or <c>failed</c>.</summary>
    public required string Status { get; init; }

    /// <summary>The HTTP status of the association file. Absent when the control plane sent no request.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>The number of the redirects. With more than zero, the check fails.</summary>
    public required int RedirectCount { get; init; }

    /// <summary>When the check ran.</summary>
    public required DateTimeOffset CheckedAt { get; init; }
}
