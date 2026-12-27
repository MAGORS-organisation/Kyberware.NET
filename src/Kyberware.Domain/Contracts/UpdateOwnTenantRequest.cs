namespace Kyberware.Domain.Contracts;

/// <summary>
/// Body of <c>PATCH /api/v1/tenants/me</c>. An absent member does not change. A tenant always has a value for both members,
/// so <c>null</c> is refused. A member that is not here, such as <c>status</c>, is refused with 400.
/// </summary>
/// <remarks>
/// A misspelled <c>consent_mode</c> that is ignored would answer 200 and leave a privacy setting as it was.
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateOwnTenantRequest
{
    /// <summary>New display name: 1 to 200 characters, without control characters.</summary>
    public Change<string> Name { get; init; }

    /// <summary>New consent mode: <c>off</c>, <c>aggregate_only</c> or <c>full</c>.</summary>
    public Change<string> ConsentMode { get; init; }
}
