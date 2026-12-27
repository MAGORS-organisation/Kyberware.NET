namespace Kyberware.Domain.Contracts;

/// <summary>
/// Body of <c>PATCH /api/v1/tenants/{id}</c>. An absent member does not change. A tenant always has a value for each of
/// these members, so <c>null</c> is refused.
/// </summary>
/// <remarks>
/// The slug is immutable. It appears in operator-facing URLs and in the audit trail, and an audit
/// trail whose subject can be renamed underneath it stops being evidence.
/// </remarks>
public sealed record UpdateTenantRequest
{
    /// <summary>New display name: 1 to 200 characters, without control characters.</summary>
    public Change<string> Name { get; init; }

    /// <summary>
    /// New consent mode: <c>off</c>, <c>aggregate_only</c> or <c>full</c>.
    /// </summary>
    /// <remarks>
    /// Tightening takes effect on the next resolve; widening does not retroactively make already
    /// collected data lawful, which is why the change is recorded in the audit trail with the old
    /// and the new value.
    /// </remarks>
    public Change<string> ConsentMode { get; init; }

    /// <summary>New lifecycle status: <c>active</c> or <c>suspended</c>.</summary>
    /// <remarks>
    /// <c>deleted</c> is not accepted here. Deletion goes through <c>DELETE</c>, which is the
    /// operation the audit trail and the soft-delete filter are both written around.
    /// </remarks>
    public Change<string> Status { get; init; }
}
