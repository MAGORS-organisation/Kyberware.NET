using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Domains;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.RateLimiting;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps the domain management routes.
/// </summary>
public static class DomainEndpointExtensions
{
    /// <summary>Maps <c>/api/v1/domains</c> and everything beneath it.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapDomains(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder domains = app.MapGroup("/api/v1/domains").WithTags("Domains");

        domains.MapGet("/", ManageDomains.ListAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListDomains")
            .WithSummary("Lists the domains of the tenant, sorted by host.")
            .WithPaging(DomainRepository.Order)
            .Produces<PagedResponse<DomainResponse>>();

        domains.MapGet("/{id:guid}", ManageDomains.GetAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("GetDomain")
            .WithSummary("Reads one domain and the state of its checks.")
            .Produces<DomainResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        domains.MapPost("/", ManageDomains.CreateAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("CreateDomain")
            .WithSummary("Registers a domain.")
            .WithDescription(
                "Each subdomain is a domain of its own, and it inherits nothing. `consent_mode_override` can only be "
                + "stricter than the consent mode of the tenant. If the installation asks for a proof of ownership, the new "
                + "domain is not active until `POST /api/v1/domains/{id}/verify-ownership` is successful. By default, an "
                + "installation asks for it as soon as it has more than one tenant. If a different tenant has the host, the "
                + "answer is `409` with the type `domain-taken`. When a DNS TXT record can prove that the host is yours, this "
                + "answer names the record in `ownership_txt_host` and `ownership_txt_value`. Publish the record, and send "
                + "the request again: you get the host if nobody verified the ownership of the other domain.")
            .Produces<DomainResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        domains.MapPatch("/{id:guid}", ManageDomains.UpdateAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateDomain")
            .WithSummary("Changes a domain.")
            .WithDescription(
                "An absent member does not change, `null` clears the member, and another value replaces it. The host cannot "
                + "change, because each short URL in use has it. For a new host, register a new domain. If the installation "
                + "asks for a proof of ownership, a domain without it cannot be switched on: the answer is `409` with the "
                + "type `domain-not-verified`.")
            .Produces<DomainResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        domains.MapDelete("/{id:guid}", ManageDomains.DeleteAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("DeleteDomain")
            .WithSummary("Deletes a domain that has no short links.")
            .WithDescription("If the domain has short links, the answer is `409` with the type `domain-in-use`.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        domains.MapPost("/{id:guid}/verify-ownership", VerifyDomain.VerifyOwnershipAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("VerifyDomainOwnership")
            .WithSummary("Looks for the DNS TXT record that proves the ownership of a domain.")
            .WithDescription(
                "`ownership_txt_host` and `ownership_txt_value` of the domain have the name and the value of the record. "
                + "When the record is correct, the domain becomes active. If not, `ok` is `false`, and `detail` says which "
                + "record the control plane expects.")
            .Produces<DomainVerificationResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        domains.MapPost("/{id:guid}/verify", VerifyDomain.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithName("VerifyDomain")
            .WithSummary("Checks the DNS name, the certificate, and the association files of a domain.")
            .WithDescription(
                "A redirect of an association file is an error, because iOS and Android do not follow it. A device can keep "
                + "an old association file for up to seven days, so a correction can need this time. A device with Android 14 or "
                + "older reads the new file only when the user installs or updates the app. `propagation_notice` says it too.")
            .Produces<DomainVerificationResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        domains.MapGet("/{id:guid}/verifications", VerifyDomain.HistoryAsync)
            .RequireAuthorization(KyberwarePolicies.DomainsRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListDomainVerifications")
            .WithSummary("Lists the results of the checks of a domain, newest first.")
            .WithDescription("The list shows since when a check fails, also when it fails only sometimes.")
            .WithPaging(DomainRepository.VerificationOrder)
            .Produces<PagedResponse<DomainVerificationRecord>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
