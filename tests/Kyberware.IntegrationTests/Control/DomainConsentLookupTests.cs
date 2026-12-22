using System.Diagnostics.CodeAnalysis;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Attribution;
using Kyberware.Domain.Privacy;
using Kyberware.Persistence.Tenancy;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The strictest consent mode override among the domains of a tenant, read from a real PostgreSQL.
/// </summary>
/// <remarks>
/// <c>POST /v1/login-hints</c> asks for it while the link of a click, and so its domain, is unknown.
/// The unit suite covers what the endpoint does with the answer. What the answer is depends on the
/// stored text, on the domains that carry no override and on the tenant filter, and an in-memory
/// stand-in decides all three by itself.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class DomainConsentLookupTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task Strictest_WhenNoDomainHasAnOverride_IsNull()
    {
        Guid tenantId = await SeedTenantAsync("consent-none", overrides: [null, null]);

        Assert.Null(await StrictestAsync(tenantId));
    }

    [RequiresDockerTheory]
    [InlineData(ConsentMode.Full, "full")]
    [InlineData(ConsentMode.AggregateOnly, "full", "aggregate_only")]
    [InlineData(ConsentMode.Off, "aggregate_only", "off", "full")]
    public async Task Strictest_AmongSeveralOverrides_IsTheMostRestrictiveOne(ConsentMode expected, params string[] overrides)
    {
        // The domain without an override follows the tenant, so it takes no part in the comparison.
        Guid tenantId = await SeedTenantAsync("consent-many", [null, .. overrides]);

        Assert.Equal(expected, await StrictestAsync(tenantId));
    }

    [RequiresDockerFact]
    public async Task Strictest_WithAnOverrideNobodyCanRead_IsOff()
    {
        // The column is free text. A value this version does not know must not count as consent.
        Guid tenantId = await SeedTenantAsync("consent-unknown", ["full", "Full"]);

        Assert.Equal(ConsentMode.Off, await StrictestAsync(tenantId));
    }

    [RequiresDockerFact]
    public async Task Strictest_IgnoresTheDomainsOfOtherTenants()
    {
        _ = await SeedTenantAsync("consent-strict", ["off"]);
        Guid relaxed = await SeedTenantAsync("consent-relaxed", ["full"]);
        Guid unset = await SeedTenantAsync("consent-unset", [null]);

        Assert.Equal(ConsentMode.Full, await StrictestAsync(relaxed));
        Assert.Null(await StrictestAsync(unset));
    }

    /// <summary>Asks the store the control plane runs with, inside the scope of the tenant.</summary>
    private async Task<ConsentMode?> StrictestAsync(Guid tenantId)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();

        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        using IDisposable tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(tenantId);

        return await scope.ServiceProvider.GetRequiredService<IAttributionStore>()
            .GetStrictestDomainConsentModeAsync(tenantId, Ct);
    }

    private async Task<Guid> SeedTenantAsync(string slug, string?[] overrides)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, slug, "full", Ct);

        foreach (string? consentOverride in overrides)
        {
            _ = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost(slug), consentOverride, cancellationToken: Ct);
        }

        return tenantId;
    }
}
