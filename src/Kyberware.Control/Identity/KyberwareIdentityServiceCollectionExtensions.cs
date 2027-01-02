using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Crypto;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The single composition entry point of the identity module.
/// </summary>
/// <remarks>
/// <para>
/// Three credentials, three authentication schemes. That separation is the trust boundary around SDK
/// keys: an SDK key ships inside an APK or an IPA and must be assumed to be in an attacker's hands,
/// so the policies that guard configuration writes simply do not list the SDK scheme among the
/// schemes they accept. No confusion of roles or scopes can make an extracted SDK key satisfy them,
/// because the authorization stack refuses the scheme before it ever looks at a claim.
/// </para>
/// <para>
/// The default is deny. The fallback policy is one nothing satisfies, so an endpoint registered
/// without <c>RequireAuthorization</c> refuses the request instead of serving it — a forgotten
/// attribute has to fail closed.
/// </para>
/// </remarks>
public static class KyberwareIdentityServiceCollectionExtensions
{
    /// <summary>
    /// Registers the authentication schemes, the authorization policies and the credential services.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">
    /// Application configuration, read for <c>Kyberware:Identity</c> and for
    /// <c>Kyberware:Crypto:ApiKeyPrefix</c>, which is the name field a control-plane key carries.
    /// </param>
    /// <returns>The same collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The SDK key name and the control-plane key name are equal, which would make the two
    /// credentials indistinguishable before verification and collapse the scheme separation into a
    /// lookup order.
    /// </exception>
    public static IServiceCollection AddKyberwareIdentity(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        IConfigurationSection section = configuration.GetSection(KyberwareIdentityOptions.SectionName);

        services.AddOptions<KyberwareIdentityOptions>()
            .Bind(section)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        KyberwareIdentityOptions identity = section.Get<KyberwareIdentityOptions>() ?? new KyberwareIdentityOptions();

        string apiKeyName =
            configuration[$"{CryptoOptions.SectionName}:ApiKeyPrefix"]?.Trim() ?? "kyberware";

        if (string.Equals(apiKeyName, identity.SdkKeyName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Kyberware:Identity:SdkKeyName must differ from Kyberware:Crypto:ApiKeyPrefix. If the two "
                + "matched, a control-plane key and an application key would be indistinguishable "
                + "before verification, and the scheme separation would become a "
                + "lookup order.");
        }

        RegisterServices(services);
        RegisterAuthentication(services, identity, apiKeyName);
        RegisterAuthorization(services, identity);

        return services;
    }

    /// <summary>Registers the credential lookup, cache, limiter and factories.</summary>
    /// <param name="services">The service collection.</param>
    private static void RegisterServices(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        // Scoped: it reads through the request's DbContext. Everything else here holds process-wide
        // state and is a singleton on purpose — the attempt limiter and the verification cache would
        // both be useless per request.
        services.TryAddScoped<KyberwareCredentialStore>();
        services.TryAddScoped<LiveCredential>();

        services.TryAddSingleton<KyberwareCredentialCache>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHostedService, CredentialCacheInvalidationSubscriber>());
        services.TryAddSingleton<KyberwareAuthAttemptLimiter>();
        services.TryAddSingleton<KyberwareKeyCheckGate>();
        services.TryAddSingleton<ValkeyRateLimitStore>();
        services.TryAddSingleton<KyberwareDecoyCredential>();
        services.TryAddSingleton<KyberwareSdkKeyFactory>();
        services.TryAddSingleton<KyberwareInstanceOperator>();

        services.AddSingleton<IAuthorizationMiddlewareResultHandler, KyberwareUncheckedKeyResultHandler>();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IAuthorizationHandler, KyberwareRoleAuthorizationHandler>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IAuthorizationHandler, KyberwareScopeAuthorizationHandler>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IAuthorizationHandler, KyberwareInstanceOperatorHandler>());
    }

    /// <summary>Registers the three authentication schemes and the selector in front of them.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="identity">The bound identity options.</param>
    /// <param name="apiKeyName">First field of a control-plane key.</param>
    private static void RegisterAuthentication(
        IServiceCollection services,
        KyberwareIdentityOptions identity,
        string apiKeyName)
    {
        AuthenticationBuilder authentication = services
            .AddAuthentication(KyberwareAuthenticationSchemes.Default)
            .AddPolicyScheme(
                KyberwareAuthenticationSchemes.Default,
                KyberwareAuthenticationSchemes.Default,
                options => options.ForwardDefaultSelector =
                    httpContext => SelectScheme(httpContext, identity, apiKeyName));

        authentication.AddScheme<KyberwareKeyAuthenticationOptions, KyberwareApiKeyAuthenticationHandler>(
            KyberwareAuthenticationSchemes.ApiKey,
            options =>
            {
                options.KeyName = apiKeyName;
                options.HeaderName = KyberwareKeyAuthenticationOptions.ApiKeyHeader;
            });

        if (identity.EnableSdkKeys)
        {
            authentication.AddScheme<KyberwareKeyAuthenticationOptions, KyberwareSdkKeyAuthenticationHandler>(
                KyberwareAuthenticationSchemes.SdkKey,
                options =>
                {
                    options.KeyName = identity.SdkKeyName;
                    options.HeaderName = KyberwareKeyAuthenticationOptions.SdkKeyHeader;
                });
        }

        if (identity.Oidc.IsConfigured)
        {
            authentication.AddJwtBearer(KyberwareAuthenticationSchemes.Oidc, options =>
            {
                options.Authority = identity.Oidc.Authority;
                options.RequireHttpsMetadata = identity.Oidc.RequireHttpsMetadata;
                options.MapInboundClaims = false;

                if (!string.IsNullOrWhiteSpace(identity.Oidc.Audience))
                {
                    options.Audience = identity.Oidc.Audience;
                }

                // The tenant and the role arrive as claims from the identity provider. Their names
                // are configuration because no two providers agree on them, and a token without the
                // tenant claim establishes no tenant at all — which the caller reader turns into a
                // refusal rather than into a request scoped to an arbitrary tenant.
                options.TokenValidationParameters.NameClaimType = "sub";
                options.TokenValidationParameters.RoleClaimType = identity.Oidc.RoleClaim;
                options.TokenValidationParameters.ValidateIssuer = true;
                options.TokenValidationParameters.ValidateLifetime = true;

                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context => KyberwareOidcClaimMapper.MapClaimsAsync(
                        context.Principal,
                        context.HttpContext.RequestServices,
                        identity.Oidc,
                        context.HttpContext.RequestAborted),
                };
            });
        }
    }

    /// <summary>
    /// Chooses which scheme a request's credential belongs to, without verifying it.
    /// </summary>
    /// <param name="httpContext">The request.</param>
    /// <param name="identity">The bound identity options.</param>
    /// <param name="apiKeyName">First field of a control-plane key.</param>
    /// <returns>The scheme to forward to.</returns>
    /// <remarks>
    /// Shape parsing is not authentication: everything decided here comes from bytes the caller
    /// supplied, and a value routed to a scheme still has to survive that scheme's verification. What
    /// the name field buys is that a key pasted into the wrong place fails with "wrong kind of key"
    /// rather than being tried against both stores in turn — which would be an oracle for which kind
    /// of credential a given prefix belongs to.
    /// </remarks>
    private static string SelectScheme(
        HttpContext httpContext,
        KyberwareIdentityOptions identity,
        string apiKeyName)
    {
        if (identity.EnableSdkKeys
            && httpContext.Request.Headers.ContainsKey(KyberwareKeyAuthenticationOptions.SdkKeyHeader))
        {
            return KyberwareAuthenticationSchemes.SdkKey;
        }

        if (httpContext.Request.Headers.ContainsKey(KyberwareKeyAuthenticationOptions.ApiKeyHeader))
        {
            return KyberwareAuthenticationSchemes.ApiKey;
        }

        string? presented = KyberwareKeyCredentialReader.Read(
            httpContext.Request,
            KyberwareKeyAuthenticationOptions.ApiKeyHeader);

        if (presented is not null)
        {
            if (identity.EnableSdkKeys
                && KyberwareKeyCredentialReader.TryReadPrefix(presented, identity.SdkKeyName, out _))
            {
                return KyberwareAuthenticationSchemes.SdkKey;
            }

            if (KyberwareKeyCredentialReader.TryReadPrefix(presented, apiKeyName, out _))
            {
                return KyberwareAuthenticationSchemes.ApiKey;
            }
        }

        // Neither key shape matched. A configured identity provider gets the token; without one the
        // request goes to the control-plane key scheme, which refuses it in constant time like any
        // other unusable credential.
        return identity.Oidc.IsConfigured
            ? KyberwareAuthenticationSchemes.Oidc
            : KyberwareAuthenticationSchemes.ApiKey;
    }

    /// <summary>Registers the authorization policies and the deny-by-default fallback.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="identity">The bound identity options.</param>
    private static void RegisterAuthorization(IServiceCollection services, KyberwareIdentityOptions identity)
    {
        string[] controlSchemes = identity.Oidc.IsConfigured
            ? [KyberwareAuthenticationSchemes.ApiKey, KyberwareAuthenticationSchemes.Oidc]
            : [KyberwareAuthenticationSchemes.ApiKey];

        AuthorizationBuilder builder = services.AddAuthorizationBuilder();

        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.LinksRead, KyberwareRoles.Viewer, KyberwareScopes.LinksRead);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.LinksWrite, KyberwareRoles.Editor, KyberwareScopes.LinksWrite);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.DomainsRead, KyberwareRoles.Viewer, KyberwareScopes.DomainsRead);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.DomainsWrite, KyberwareRoles.Admin, KyberwareScopes.DomainsWrite);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.AppsRead, KyberwareRoles.Viewer, KyberwareScopes.AppsRead);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.AppsWrite, KyberwareRoles.Admin, KyberwareScopes.AppsWrite);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.TenantsRead, KyberwareRoles.Viewer, KyberwareScopes.TenantsRead);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.OwnTenantWrite, KyberwareRoles.Owner, KyberwareScopes.TenantsWrite);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.KeysRead, KyberwareRoles.Admin, KyberwareScopes.KeysRead);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.KeysWrite, KyberwareRoles.Owner, KyberwareScopes.KeysWrite);
        AddControlPolicy(builder, controlSchemes, KyberwarePolicies.AnalyticsRead, KyberwareRoles.Viewer, KyberwareScopes.AnalyticsRead);

        // Tenant management additionally requires the caller to be recognised as the instance
        // operator: every tenant has an owner, so the owner role alone cannot be the gate.
        builder.AddPolicy(KyberwarePolicies.TenantsWrite, policy => policy
            .AddAuthenticationSchemes(controlSchemes)
            .RequireAuthenticatedUser()
            .AddRequirements(
                new KyberwareRoleRequirement(KyberwareRoles.Owner),
                new KyberwareScopeRequirement(KyberwareScopes.TenantsWrite),
                new KyberwareInstanceOperatorRequirement()));

        // The only policy that accepts the SDK scheme, and the only policy the SDK scheme can
        // satisfy.
        builder.AddPolicy(KyberwarePolicies.SdkIngest, policy => policy
            .AddAuthenticationSchemes(KyberwareAuthenticationSchemes.SdkKey)
            .RequireAuthenticatedUser()
            .AddRequirements(new KyberwareScopeRequirement(KyberwareScopes.SdkIngest)));

        builder.AddPolicy(KyberwarePolicies.Deny, policy => policy.RequireAssertion(static _ => false));

        // Deny by default. An endpoint that named no policy is refused rather than served, so a
        // forgotten RequireAuthorization is a broken endpoint and not an open one.
        builder.SetFallbackPolicy(new AuthorizationPolicyBuilder()
            .RequireAssertion(static _ => false)
            .Build());
    }

    /// <summary>Adds one control-plane policy: a role floor and a scope, together.</summary>
    /// <param name="builder">The authorization builder.</param>
    /// <param name="schemes">Schemes the policy accepts. The SDK scheme is never among them.</param>
    /// <param name="policyName">Name of the policy.</param>
    /// <param name="minimumRole">Weakest role that satisfies it.</param>
    /// <param name="scope">Scope the operation needs.</param>
    /// <remarks>
    /// Role and scope are an AND, never an OR. The role sets the ceiling of what a credential may
    /// ever do; the scope list, when the key carries one, lowers it further. Both are checked.
    /// </remarks>
    private static void AddControlPolicy(
        AuthorizationBuilder builder,
        string[] schemes,
        string policyName,
        string minimumRole,
        string scope) =>
        builder.AddPolicy(policyName, policy => policy
            .AddAuthenticationSchemes(schemes)
            .RequireAuthenticatedUser()
            .AddRequirements(
                new KyberwareRoleRequirement(minimumRole),
                new KyberwareScopeRequirement(scope)));
}
