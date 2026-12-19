namespace Kyberware.Domain.Contracts;

/// <summary>
/// An abuse report as an operator sees it.
/// </summary>
/// <remarks>
/// Wider than <see cref="AbuseReportResponse"/>, which is what the anonymous reporter receives and
/// deliberately carries nothing but an identifier, a status and a time. The reporter's address
/// never appears in either: only the fact that there is one, so the operator knows whether a reply
/// is possible at all.
/// </remarks>
public sealed record AbuseReportDetailResponse
{
    /// <summary>Report identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>Tenant that owns the reported link.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Reported link, as text because link identifiers are 64 bit.</summary>
    public required string LinkId { get; init; }

    /// <summary>Reported reason.</summary>
    public required string Reason { get; init; }

    /// <summary>Free text supplied by the reporter.</summary>
    public string? Details { get; init; }

    /// <summary>Current status.</summary>
    public required string Status { get; init; }

    /// <summary>Whether the reporter left a contact address, which is stored only as a hash.</summary>
    public required bool HasReporterContact { get; init; }

    /// <summary>When the report was received. The reaction target runs from here.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the report was closed, if it has been.</summary>
    public DateTimeOffset? ResolvedAt { get; init; }

    /// <summary>What the operator decided and why.</summary>
    public string? ResolutionNote { get; init; }
}
