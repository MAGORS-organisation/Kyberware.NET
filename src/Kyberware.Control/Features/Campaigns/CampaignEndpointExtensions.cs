using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Campaigns;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.RateLimiting;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps the campaign routes.
/// </summary>
/// <remarks>
/// The policies are the ones of the short links: who can read a link can read the campaign that it names, and who can create
/// links can also prepare the values for them.
/// </remarks>
public static class CampaignEndpointExtensions
{
    /// <summary>What a campaign accepts although a link does not.</summary>
    private const string CheckedInALink =
        "A campaign can be incomplete: the control plane checks its values when a short link uses them. An unsafe target "
        + "URL, routing rules that are not valid, a wrong deep link path and too many tags are thus stored here, and each new "
        + "link that gets them is refused. The error then names the member of the link.";

    /// <summary>Maps <c>/api/v1/campaigns</c>.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapCampaigns(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder campaigns = app.MapGroup("/api/v1/campaigns").WithTags("Campaigns");

        campaigns.MapGet("/", ManageCampaigns.ListAsync)
            .RequireAuthorization(KyberwarePolicies.LinksRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListCampaigns")
            .WithSummary("Lists the campaigns, newest first.")
            .WithPaging(CampaignStore.Order)
            .Produces<PagedResponse<CampaignResponse>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        campaigns.MapGet("/{id:guid}", ManageCampaigns.GetAsync)
            .RequireAuthorization(KyberwarePolicies.LinksRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("GetCampaign")
            .WithSummary("Reads one campaign.")
            .Produces<CampaignResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        campaigns.MapPost("/", ManageCampaigns.CreateAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("CreateCampaign")
            .WithSummary("Creates a campaign.")
            .WithDescription(
                "A campaign is a named set of values. When a new link names the campaign in "
                + "campaign_id, it gets the UTM parameters, the routing rules, the tags and the "
                + "defaults that it does not state for itself. " + CheckedInALink)
            .Produces<CampaignResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        campaigns.MapPatch("/{id:guid}", ManageCampaigns.UpdateAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateCampaign")
            .WithSummary("Changes a campaign.")
            .WithDescription(
                "An absent member does not change, null clears the member, and another value replaces "
                + "it. Links already created from the campaign keep the values they were given. A "
                + "campaign is a starting point, not a live inheritance. " + CheckedInALink)
            .Produces<CampaignResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        campaigns.MapDelete("/{id:guid}", ManageCampaigns.DeleteAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("DeleteCampaign")
            .WithSummary("Removes a campaign.")
            .WithDescription(
                "Links already created from the campaign keep the values they were given, and its identifier in campaign_id.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
