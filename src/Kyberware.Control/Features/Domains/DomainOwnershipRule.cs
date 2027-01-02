using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;

using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Domains;

/// <summary>
/// Decides whether a domain must prove its ownership with a DNS TXT record before it becomes active.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="KyberwareControlOptions.RequireDomainOwnershipVerification"/> decides when it has a value. Without one, the
/// proof is necessary as soon as the instance has a second tenant, because a tenant could otherwise take the host of
/// another one. A suspended tenant counts, because it can become active again.
/// </para>
/// <para>
/// The number of tenants needs no lock. A new tenant can only send a request after it is stored, and its own request
/// then finds two tenants. A domain that the first tenant adds at the same moment is as if it was there before, and the
/// owner of its host can take the host with the DNS record.
/// </para>
/// </remarks>
public sealed class DomainOwnershipRule
{
    private readonly KyberwareControlOptions _options;
    private readonly KyberwareInstanceOperator _operator;
    private readonly TenantRepository _tenants;

    /// <summary>Creates the rule.</summary>
    /// <param name="options">Control-plane options.</param>
    /// <param name="instanceOperator">Knows whether a configured tenant operates the instance, which ends the single-tenant mode.</param>
    /// <param name="tenants">Tenant storage.</param>
    public DomainOwnershipRule(
        IOptions<KyberwareControlOptions> options,
        KyberwareInstanceOperator instanceOperator,
        TenantRepository tenants)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(instanceOperator);
        ArgumentNullException.ThrowIfNull(tenants);

        _options = options.Value;
        _operator = instanceOperator;
        _tenants = tenants;
    }

    /// <summary>Whether a domain without a proof stays inactive now.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the proof is necessary.</returns>
    public async Task<bool> IsProofRequiredAsync(CancellationToken cancellationToken)
    {
        if (_options.RequireDomainOwnershipVerification is { } configured)
        {
            return configured;
        }

        if (_options.SingleTenant && !_operator.IsConfigured)
        {
            return false;
        }

        return await _tenants.CountAsync(includeDeleted: false, cancellationToken) > 1;
    }
}
