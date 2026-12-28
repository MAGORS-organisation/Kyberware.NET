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
            .WithSummary("Reads your own tenant.")
            .WithDescription("This is the tenant of the credential.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapPatch("/me", ManageTenants.UpdateOwnAsync)
            .RequireAuthorization(KyberwarePolicies.OwnTenantWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateOwnTenant")
            .WithSummary("Changes the display name or the consent mode of your own tenant.")
            .WithDescription(
                "An absent member does not change. The new consent mode can be stricter or wider. It does not change the "
                + "data that is already stored, and a domain with a stricter consent mode of its own keeps it. The audit log "
                + "of the tenant has the old and the new value. Only the instance operator can change the status, and nobody "
                + "can change the slug.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapGet("/", ManageTenants.ListAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListTenants")
            .WithSummary("Lists the tenants of the installation.")
            .WithPaging(TenantRepository.Order)
            .Produces<PagedResponse<TenantResponse>>();

        tenants.MapGet("/{id:guid}", ManageTenants.GetAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("GetTenant")
            .WithSummary("Reads one tenant.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapPost("/", ManageTenants.CreateAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("CreateTenant")
            .WithSummary("Creates a tenant.")
            .WithDescription(
                "Without `consent_mode`, the tenant gets the default of the installation (`Kyberware:Privacy:ConsentMode`). "
                + "This is `aggregate_only` if the operator does not set another one. Nobody can change the slug later, and "
                + "no other tenant can get it, also after a deletion. An installation that permits only one tenant answers "
                + "`409` with the type `single-tenant-limit`.")
            .Produces<TenantResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict);

        tenants.MapPatch("/{id:guid}", ManageTenants.UpdateAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateTenant")
            .WithSummary("Changes the display name, the consent mode, or the status of a tenant.")
            .WithDescription(
                "An absent member does not change. The keys of a suspended tenant do not work, and its short links answer "
                + "`404`. A new consent mode does not change the data that is already stored. Nobody can change the slug. The "
                + "tenant of the instance operator cannot be suspended: the answer is `409` with the type `write-conflict`.")
            .Produces<TenantResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapDelete("/{id:guid}", ManageTenants.DeleteAsync)
            .RequireAuthorization(KyberwarePolicies.TenantsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("DeleteTenant")
            .WithSummary("Deletes a tenant.")
            .WithDescription(
                "The keys of the tenant do not work anymore, and its short links answer `404`. The data of the tenant stay "
                + "in the database, and no other tenant can get its slug. The tenant of the instance operator cannot be "
                + "deleted: the answer is `409` with the type `write-conflict`.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
