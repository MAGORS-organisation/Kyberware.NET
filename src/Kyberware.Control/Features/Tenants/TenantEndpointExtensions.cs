using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Features.Tenants;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.RateLimiting;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps the tenant management routes.
/// </summary>
/// <remarks>
/// Everything except <c>/tenants/me</c> is instance administration, which is why those routes carry
/// the tenant write policy: holding the owner role inside some tenant is not enough to manage
/// another one.
/// </remarks>
public static class TenantEndpointExtensions
{
    /// <summary>Maps <c>/api/v1/tenants</c> and everything beneath it.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapTenants(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder tenants = app.MapGroup("/api/v1/tenants").WithTags("Tenants");

        tenants.MapGet("/me", ManageTenants.GetOwnAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("GetOwnTenant")
            .WithSummary("Reads the tenant the presented credential belongs to.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapPatch("/me", ManageTenants.UpdateOwnAsync)
            .RequireAuthorization(KyberwarePolicies.OwnTenantWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateOwnTenant")
            .WithSummary("Changes the display name or the consent mode of the caller's own tenant.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapGet("/", ManageTenants.ListAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListTenants")
            .WithSummary("Lists every tenant on the instance.")
            .WithPaging(TenantRepository.Order)
            .Produces<PagedResponse<TenantResponse>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        tenants.MapGet("/{id:guid}", ManageTenants.GetAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("GetTenant")
            .WithSummary("Reads one tenant.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapPost("/", ManageTenants.CreateAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("CreateTenant")
            .WithSummary("Provisions a tenant.")
            .Produces<TenantResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        tenants.MapPatch("/{id:guid}", ManageTenants.UpdateAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateTenant")
            .WithSummary("Changes a tenant's name, consent mode or status.")
            .WithDescription(
                "The slug is immutable: it appears in the audit trail, and a trail whose subject can "
                + "be renamed underneath it stops being evidence. A consent mode change is recorded "
                + "with both the old and the new value and drops every cached snapshot of the tenant.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapDelete("/{id:guid}", ManageTenants.DeleteAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("DeleteTenant")
            .WithSummary("Deactivates a tenant without removing its rows.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
