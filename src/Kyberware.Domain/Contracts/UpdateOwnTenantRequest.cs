namespace Kyberware.Domain.Contracts;

/// <summary>
/// Body of <c>PATCH /api/v1/tenants/me</c>. Every member is optional; only the supplied ones change.
/// A member that is not here, such as <c>status</c>, is refused with 400.
/// </summary>
/// <remarks>
/// A misspelled <c>consent_mode</c> that is ignored would answer 200 and leave a privacy setting as it was.
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateOwnTenantRequest
{
    /// <summary>New display name: 1 to 200 characters, without control characters.</summary>
    public string? Name { get; init; }

    /// <summary>New consent mode: <c>off</c>, <c>aggregate_only</c> or <c>full</c>.</summary>
    public string? ConsentMode { get; init; }
}
