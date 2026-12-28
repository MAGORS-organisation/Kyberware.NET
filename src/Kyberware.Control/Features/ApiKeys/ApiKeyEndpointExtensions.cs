using Kyberware.Control.Configuration;
using Kyberware.Control.Features.ApiKeys;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.RateLimiting;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps the API key routes.
/// </summary>
public static class ApiKeyEndpointExtensions
{
    /// <summary>Maps <c>/api/v1/api-keys</c> and everything beneath it.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapApiKeys(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder keys = app.MapGroup("/api/v1/api-keys").WithTags("API keys");

        keys.MapGet("/", ManageApiKeys.ListAsync)
            .RequireAuthorization(KyberwarePolicies.KeysRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListApiKeys")
            .WithSummary("Lists the API keys, newest first, without their secrets.")
            .WithDescription("`last_used_at` shows the keys that nobody uses anymore.")
            .WithPaging(ApiKeyRepository.Order)
            .Produces<PagedResponse<ApiKeyResponse>>();

        keys.MapPost("/", ManageApiKeys.CreateAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency(IdempotentReplay.NeverReplayOneTimeSecret)
            .WithName("CreateApiKey")
            .WithSummary("Creates an API key.")
            .WithDescription(
                "Only this answer has the secret. The control plane stores only its hash, so nobody can read it again. The "
                + "new key cannot have a stronger role than the credential that creates it, or a scope that this credential "
                + "does not have.")
            .Produces<ApiKeyCreatedResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict);

        keys.MapDelete("/{id:guid}", ManageApiKeys.RevokeAsync)
            .RequireAuthorization(KyberwarePolicies.KeysWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("RevokeApiKey")
            .WithSummary("Revokes an API key.")
            .WithDescription(
                "The key does not work anymore. The list has it only with `include_revoked=true`. A key cannot revoke "
                + "itself when no other active key can manage API keys: the answer is `409` with the type `write-conflict`.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }
}
