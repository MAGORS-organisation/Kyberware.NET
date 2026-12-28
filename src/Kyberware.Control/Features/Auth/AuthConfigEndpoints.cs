using Kyberware.Control.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Auth;

/// <summary>
/// Public authentication and OIDC discovery endpoints for sign-in clients such as the Kyberware CLI.
/// </summary>
public static class AuthConfigEndpoints
{
    /// <summary>
    /// Maps the public authentication configuration route.
    /// </summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The builder, for chaining.</returns>
    public static IEndpointRouteBuilder MapAuthConfig(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/api/v1/auth/config", (IOptions<KyberwareIdentityOptions> options) =>
        {
            KyberwareOidcOptions oidc = options.Value.Oidc;
            return TypedResults.Ok(new AuthConfigResponse
            {
                OidcEnabled = oidc.IsConfigured,
                Authority = oidc.IsConfigured ? oidc.Authority : null,
                ClientId = oidc.IsConfigured ? oidc.ClientId : null,
                Audience = oidc.IsConfigured ? oidc.Audience : null,
                Scopes = oidc.IsConfigured ? [.. oidc.Scopes] : [],
            });
        })
        .AllowAnonymous()
        .WithName("GetAuthConfig")
        .WithSummary("Says how a person signs in with single sign-on (OIDC).")
        .WithDescription(
            "The CLI client reads it before a sign-in. Without an identity provider, `oidc_enabled` is `false`.")
        .WithTags("Auth")
        .Produces<AuthConfigResponse>();

        return app;
    }
}
