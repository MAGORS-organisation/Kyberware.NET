using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Apps;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.RateLimiting;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps the application registration routes.
/// </summary>
public static class AppEndpointExtensions
{
    /// <summary>The limit of a domain, for the two routes that pair an application with one.</summary>
    private static readonly string AppsOfADomain = string.Create(
        CultureInfo.InvariantCulture,
        $"A domain can have at most {AppRepository.MaxAppsPerDomain} applications. If a domain of `domain_ids` already has them, the "
        + $"answer is `409` with the type `quota-exceeded`, and nothing changes.");

    /// <summary>The check of the store URL, for the two routes that store one.</summary>
    private const string SafeStoreUrl =
        "The control plane checks a new `store_url` as the target URL of a short link. If the URL is not safe, the answer is `422` "
        + "with the type `unsafe-target`, and nothing changes.";

    /// <summary>Maps <c>/api/v1/apps</c> and everything beneath it.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapApps(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder apps = app.MapGroup("/api/v1/apps").WithTags("Applications");

        apps.MapGet("/", ManageApps.ListAsync)
            .RequireAuthorization(KyberwarePolicies.AppsRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListApps")
            .WithSummary("Lists the applications, sorted by platform and bundle identifier.")
            .WithPaging(AppRepository.Order)
            .Produces<PagedResponse<AppResponse>>();

        apps.MapGet("/{id:guid}", ManageApps.GetAsync)
            .RequireAuthorization(KyberwarePolicies.AppsRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("GetApp")
            .WithSummary("Reads one application.")
            .Produces<AppResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        apps.MapPost("/", ManageApps.CreateAsync)
            .RequireAuthorization(KyberwarePolicies.AppsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("CreateApp")
            .WithSummary("Registers an application.")
            .WithDescription(
                "An iOS application needs `team_id`. An Android application needs the SHA-256 fingerprints of its signing "
                + "certificates: `play_signing_fingerprints` for the ones from the Play Console, and `cert_fingerprints` for the "
                + "others. The association file has both. With only the fingerprint of your upload certificate, the App Links "
                + "work in a build from your computer, but not in an installation from Google Play. `warnings` of the answer says "
                + "what can go wrong.\n\n"
                + AppsOfADomain + "\n\n" + SafeStoreUrl)
            .Produces<AppResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        apps.MapPatch("/{id:guid}", ManageApps.UpdateAsync)
            .RequireAuthorization(KyberwarePolicies.AppsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateApp")
            .WithSummary("Changes an application.")
            .WithDescription(
                "An absent member does not change, `null` clears the member, and another value replaces it. A list is "
                + "replaced as a whole. The platform and the bundle identifier cannot change.\n\n"
                + AppsOfADomain + "\n\n" + SafeStoreUrl)
            .Produces<AppResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        apps.MapDelete("/{id:guid}", ManageApps.DeleteAsync)
            .RequireAuthorization(KyberwarePolicies.AppsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("DeleteApp")
            .WithSummary("Deletes an application and its SDK keys.")
            .WithDescription(
                "An app that uses one of these keys gets `401` on the routes below `/v1`. The association files of the "
                + "domains do not have the application anymore.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        apps.MapGet("/{id:guid}/sdk-keys", AppSdkKeys.ListAsync)
            .RequireAuthorization(KyberwarePolicies.AppsRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListSdkKeys")
            .WithSummary("Lists the SDK keys of an application, newest first, without their secrets.")
            .WithDescription("A revoked key stays in the list with `is_active: false`.")
            .WithPaging(AppSdkKeys.Order)
            .Produces<PagedResponse<SdkKeyResponse>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        apps.MapPost("/{id:guid}/sdk-keys", AppSdkKeys.CreateAsync)
            .RequireAuthorization(KyberwarePolicies.AppsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency(IdempotentReplay.NeverReplayOneTimeSecret)
            .WithName("CreateSdkKey")
            .WithSummary("Creates an SDK key for an application.")
            .WithDescription(
                "Only this answer has the secret. The key works only on the routes below `/v1`, and it can change no "
                + "configuration. So it can be a part of an app.")
            .Produces<SdkKeyCreatedResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        apps.MapDelete("/{id:guid}/sdk-keys/{key_id:guid}", AppSdkKeys.RevokeAsync)
            .RequireAuthorization(KyberwarePolicies.AppsWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("RevokeSdkKey")
            .WithSummary("Revokes an SDK key.")
            .WithDescription("The key does not work anymore. It stays in the list with `is_active: false`.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
