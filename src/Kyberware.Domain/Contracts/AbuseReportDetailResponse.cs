namespace Kyberware.Domain.Contracts;

/// <summary>An abuse report, for the tenant of the short link and for the instance operator.</summary>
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

    /// <summary>The reported short link. It is a text, because the number has 64 bits.</summary>
    public required string LinkId { get; init; }

    /// <summary>Reported reason.</summary>
    public required string Reason { get; init; }

    /// <summary>The text of the reporter.</summary>
    public string? Details { get; init; }

    /// <summary>
    /// The status: <c>new</c>, <c>triaged</c>, <c>confirmed</c>, <c>rejected</c> or <c>resolved</c>. A report is closed when it
    /// is <c>rejected</c> or <c>resolved</c>.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>Whether the reporter left an e-mail address. The control plane stores only its hash.</summary>
    public required bool HasReporterContact { get; init; }

    /// <summary>When the report was received.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the report was closed. Absent while it is not closed.</summary>
    public DateTimeOffset? ResolvedAt { get; init; }

    /// <summary>What the operator decided and why.</summary>
    public string? ResolutionNote { get; init; }
}
