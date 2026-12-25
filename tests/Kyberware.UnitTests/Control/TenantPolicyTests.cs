using System.Security.Claims;

using Kyberware.Control.Identity;

using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Who may change a tenant: its own owner on <see cref="KyberwarePolicies.OwnTenantWrite"/>, and nobody but the
/// instance operator on <see cref="KyberwarePolicies.TenantsWrite"/>.
/// </summary>
public sealed class TenantPolicyTests
{
    [Theory]
    [InlineData(KyberwareRoles.Owner, "", true)]
    [InlineData(KyberwareRoles.Owner, "tenants:write", true)]
    [InlineData(KyberwareRoles.Owner, "links:read tenants:write", true)]
    [InlineData(KyberwareRoles.Owner, "keys:write tenants:read", false)]
    [InlineData(KyberwareRoles.Admin, "", false)]
    [InlineData(KyberwareRoles.Admin, "tenants:write", false)]
    [InlineData(KyberwareRoles.Editor, "", false)]
    [InlineData(KyberwareRoles.Viewer, "", false)]
    [InlineData(null, "sdk:ingest", false)]
    [InlineData(null, "tenants:write", false)]
    public async Task OwnTenantWrite_AdmitsAnOwner_WithoutTheOperator(string? role, string scopes, bool admitted)
    {
        await using ServiceProvider services = Services();
        IAuthorizationService authorization = services.GetRequiredService<IAuthorizationService>();
        ClaimsPrincipal caller = Caller(role, scopes);

        AuthorizationResult own = await authorization.AuthorizeAsync(caller, resource: null, KyberwarePolicies.OwnTenantWrite);
        AuthorizationResult any = await authorization.AuthorizeAsync(caller, resource: null, KyberwarePolicies.TenantsWrite);

        Assert.Equal(admitted, own.Succeeded);

        // No operator is known here, so the routes that can address another tenant stay closed for everybody.
        Assert.False(any.Succeeded);
    }

    /// <summary>The identity module as the control plane composes it, without a store: no policy here reads one.</summary>
    private static ServiceProvider Services() =>
        new ServiceCollection()
            .AddLogging()
            .AddKyberwareIdentity(new ConfigurationBuilder().Build())
            .BuildServiceProvider();

    private static ClaimsPrincipal Caller(string? role, string scopes)
    {
        List<Claim> claims = [new(KyberwareClaimTypes.TenantId, Guid.NewGuid().ToString())];

        if (role is not null)
        {
            claims.Add(new Claim(KyberwareClaimTypes.Role, role));
        }

        claims.AddRange(scopes
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(static scope => new Claim(KyberwareClaimTypes.Scope, scope)));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
    }
}
