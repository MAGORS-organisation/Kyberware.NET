using System.Security.Claims;
using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Verifies that OIDC token claims are correctly mapped to internal KyberwareClaimTypes, and that
/// the mapping fails closed.
/// </summary>
public sealed class OidcClaimMappingTests
{
    private const string Person = "6f1f2f0c-5b0a-4f1c-9d6e-0c1f6d7a4b21";
    private const string OtherPerson = "b7a1c9de-2f43-4c55-8a10-3e9d5f6b7c88";

    private static readonly KyberwareOidcOptions Oidc = new()
    {
        TenantClaim = "kyberware_tenant",
        RoleClaim = "kyberware_role",
    };

    [Fact]
    public async Task MapClaimsAsync_MapsTenantAndRoleAndActor()
    {
        Guid tenantId = Guid.NewGuid();
        Guid subId = Guid.NewGuid();
        DateTimeOffset createdAt = new(2026, 2, 3, 4, 5, 6, TimeSpan.Zero);

        ClaimsPrincipal principal = Principal(
            new Claim("sub", subId.ToString()),
            new Claim("kyberware_tenant", tenantId.ToString()),
            new Claim("kyberware_role", "Admin"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(tenantId, "acme", createdAt)),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Equal(tenantId.ToString(), principal.FindFirstValue(KyberwareClaimTypes.TenantId));
        Assert.Equal(createdAt.ToString("O"), principal.FindFirstValue(KyberwareClaimTypes.TenantCreatedAt));
        Assert.Equal("admin", principal.FindFirstValue(KyberwareClaimTypes.Role));
        Assert.Equal(subId.ToString(), principal.FindFirstValue(KyberwareClaimTypes.ActorId));
        Assert.Equal(KyberwareCaller.UserActor, principal.FindFirstValue(KyberwareClaimTypes.ActorType));

        KyberwareCaller? caller = principal.GetKyberwareCaller();
        Assert.NotNull(caller);
        Assert.Equal(tenantId, caller.TenantId);
        Assert.Equal("admin", caller.Role);
        Assert.Equal(subId, caller.ActorId);
        Assert.Equal(createdAt, caller.TenantCreatedAt);
    }

    /// <summary>In a token of Microsoft Entra ID, <c>sub</c> is not a UUID, and <c>oid</c> is the UUID of the person.</summary>
    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAIkzqFVrSaSaFHy782bbtaQ", Person, null, Person)]
    [InlineData(Person, OtherPerson, OtherPerson, Person)]
    [InlineData("someone@example.com", "someone", Person, Person)]
    [InlineData("auth0|5f7c8ec7c33c6c004bbafe82", null, null, null)]
    public async Task MapClaimsAsync_TheActorIsTheFirstIdentifierThatIsAUuid(
        string sub, string? oid, string? nameIdentifier, string? actor)
    {
        Guid tenantId = Guid.NewGuid();
        ClaimsPrincipal principal = Principal(
            new Claim(ClaimTypes.NameIdentifier, nameIdentifier ?? string.Empty),
            new Claim("oid", oid ?? string.Empty),
            new Claim("sub", sub),
            new Claim("kyberware_tenant", tenantId.ToString()));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(tenantId, "acme")),
            Oidc,
            TestContext.Current.CancellationToken);

        KyberwareCaller? caller = principal.GetKyberwareCaller();
        Assert.NotNull(caller);
        Assert.Equal(actor, caller.ActorId?.ToString());
        Assert.Equal(KyberwareCaller.UserActor, caller.ActorType);
    }

    [Fact]
    public async Task MapClaimsAsync_ResolvesActiveTenantBySlug()
    {
        Guid tenantId = Guid.NewGuid();

        ClaimsPrincipal principal = Principal(
            new Claim("kyberware_tenant", "acme"),
            new Claim("kyberware_role", "editor"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(tenantId, "acme")),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Equal(tenantId, principal.GetKyberwareCaller()?.TenantId);
    }

    [Fact]
    public async Task MapClaimsAsync_WithoutTenantLookupService_FailsClosed()
    {
        ClaimsPrincipal principal = Principal(
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("kyberware_tenant", Guid.NewGuid().ToString()),
            new Claim("kyberware_role", "owner"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            EmptyServices(),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Null(principal.FindFirstValue(KyberwareClaimTypes.TenantId));
        Assert.Null(principal.GetKyberwareCaller());
    }

    [Theory]
    [InlineData(TenantStatuses.Suspended)]
    [InlineData(TenantStatuses.Deleted)]
    public async Task MapClaimsAsync_NonActiveTenant_FailsClosed(string status)
    {
        Guid tenantId = Guid.NewGuid();
        Tenant inactive = ActiveTenant(tenantId, "inactive");
        inactive.Status = status;

        ClaimsPrincipal principal = Principal(
            new Claim("kyberware_tenant", tenantId.ToString()),
            new Claim("kyberware_role", "owner"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(inactive),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Null(principal.FindFirstValue(KyberwareClaimTypes.TenantId));
        Assert.Null(principal.GetKyberwareCaller());
    }

    [Fact]
    public async Task MapClaimsAsync_WithoutTenantClaim_EstablishesNoTenant_EvenWhenAnInstanceTenantIsConfigured()
    {
        Guid instanceTenant = Guid.NewGuid();
        ServiceCollection services = new();
        services.AddSingleton(Options.Create(new KyberwareControlOptions { InstanceTenantId = instanceTenant }));
        services.AddSingleton<ITenantLookup>(new FakeTenantLookup([ActiveTenant(instanceTenant, "ops")]));

        ClaimsPrincipal principal = Principal(
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("kyberware_role", "owner"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            services.BuildServiceProvider(),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Null(principal.FindFirstValue(KyberwareClaimTypes.TenantId));
        Assert.Null(principal.GetKyberwareCaller());
    }

    [Fact]
    public async Task MapClaimsAsync_WithoutTenantClaim_UsesTheExplicitDefaultTenant()
    {
        Guid defaultTenant = Guid.NewGuid();
        KyberwareOidcOptions oidc = new()
        {
            TenantClaim = "kyberware_tenant",
            RoleClaim = "kyberware_role",
            DefaultTenant = defaultTenant.ToString(),
        };

        ClaimsPrincipal principal = Principal(new Claim("kyberware_role", "viewer"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(defaultTenant, "default")),
            oidc,
            TestContext.Current.CancellationToken);

        Assert.Equal(defaultTenant, principal.GetKyberwareCaller()?.TenantId);
    }

    [Fact]
    public async Task MapClaimsAsync_TwoDifferentTenantClaims_EstablishNoTenant()
    {
        Guid t1 = Guid.NewGuid();
        Guid t2 = Guid.NewGuid();

        ClaimsPrincipal principal = Principal(
            new Claim("kyberware_tenant", t1.ToString()),
            new Claim("kyberware_tenant", t2.ToString()),
            new Claim("kyberware_role", "owner"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(t1, "one"), ActiveTenant(t2, "two")),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Null(principal.GetKyberwareCaller());
    }

    [Fact]
    public async Task MapClaimsAsync_DiscardsInternalClaimsTheTokenBrought()
    {
        Guid realTenant = Guid.NewGuid();
        Guid forgedTenant = Guid.NewGuid();

        ClaimsPrincipal principal = Principal(
            new Claim("kyberware_tenant", realTenant.ToString()),
            new Claim(KyberwareClaimTypes.TenantId, forgedTenant.ToString()),
            new Claim(KyberwareClaimTypes.Role, "owner"),
            new Claim("kyberware_role", "viewer"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(realTenant, "real"), ActiveTenant(forgedTenant, "forged")),
            Oidc,
            TestContext.Current.CancellationToken);

        KyberwareCaller? caller = principal.GetKyberwareCaller();
        Assert.NotNull(caller);
        Assert.Equal(realTenant, caller.TenantId);
        Assert.Equal("viewer", caller.Role);
    }

    [Fact]
    public async Task MapClaimsAsync_IgnoresUnknownRolesAndOtherRoleClaims()
    {
        Guid tenantId = Guid.NewGuid();
        ClaimsPrincipal principal = Principal(
            new Claim("kyberware_tenant", tenantId.ToString()),
            new Claim("kyberware_role", "superuser"),
            new Claim("role", "owner"),
            new Claim(ClaimTypes.Role, "owner"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(tenantId, "acme")),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, principal.GetKyberwareCaller()?.Role);
    }

    [Fact]
    public async Task MapClaimsAsync_SeveralKnownRoles_GrantsTheHighest()
    {
        Guid tenantId = Guid.NewGuid();
        ClaimsPrincipal principal = Principal(
            new Claim("kyberware_tenant", tenantId.ToString()),
            new Claim("kyberware_role", "viewer"),
            new Claim("kyberware_role", "editor"));

        await KyberwareOidcClaimMapper.MapClaimsAsync(
            principal,
            ServicesWithTenants(ActiveTenant(tenantId, "acme")),
            Oidc,
            TestContext.Current.CancellationToken);

        Assert.Equal("editor", principal.GetKyberwareCaller()?.Role);
    }

    [Fact]
    public void GetKyberwareCaller_PrincipalNamingTwoTenants_HasNoCaller()
    {
        ClaimsPrincipal principal = new();
        principal.AddIdentity(new ClaimsIdentity(
            [new Claim(KyberwareClaimTypes.TenantId, Guid.NewGuid().ToString()), new Claim(KyberwareClaimTypes.Role, "owner")],
            "sdk"));
        principal.AddIdentity(new ClaimsIdentity(
            [new Claim(KyberwareClaimTypes.TenantId, Guid.NewGuid().ToString()), new Claim(KyberwareClaimTypes.Role, "owner")],
            "api"));

        Assert.Null(principal.GetKyberwareCaller());
    }

    private static Tenant ActiveTenant(Guid id, string slug, DateTimeOffset? createdAt = null) => new()
    {
        Id = id,
        Slug = slug,
        Name = slug,
        Status = TenantStatuses.Active,
        CreatedAt = createdAt ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
    };

    private static ClaimsPrincipal Principal(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, "TestAuth"));

    private static ServiceProvider EmptyServices() => new ServiceCollection().BuildServiceProvider();

    private static ServiceProvider ServicesWithTenants(params Tenant[] tenants) =>
        new ServiceCollection()
            .AddSingleton<ITenantLookup>(new FakeTenantLookup(tenants))
            .BuildServiceProvider();

    private sealed class FakeTenantLookup(IReadOnlyList<Tenant> tenants) : ITenantLookup
    {
        public Task<Tenant?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(tenants.FirstOrDefault(t => t.Id == id));

        public Task<Tenant?> FindBySlugAsync(string slug, CancellationToken cancellationToken) =>
            Task.FromResult(tenants.FirstOrDefault(t => string.Equals(t.Slug, slug, StringComparison.OrdinalIgnoreCase)));
    }
}
