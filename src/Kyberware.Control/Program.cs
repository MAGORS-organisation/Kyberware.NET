using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Auth;
using Kyberware.Control.Features.Bootstrap;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.Extensions.Options;

using Scalar.AspNetCore;

// The control plane's composition root. Modules come in only through the Add* registrations and the
// Map* endpoint calls below; every module owns its own wiring, so this file stays a list of what the
// deployment unit is made of rather than a place where configuration accumulates.

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Before a module reads the configuration: the binder ignores a key that it does not know, so an old name would do nothing.
IReadOnlyList<RenamedSetting> oldNames = RenamedSettings.Apply(builder.Configuration, RenamedControlSettings.All);

builder.Services
    .AddKyberwareControlCore(builder.Configuration)
    .AddKyberwareTelemetry(builder.Configuration)
    .AddKyberwarePersistence(builder.Configuration)
    .AddKyberwareCrypto(builder.Configuration)
    .AddKyberwareAnalytics(builder.Configuration)
    .AddKyberwareAttribution(builder.Configuration)
    .AddKyberwareAbuse(builder.Configuration)
    .AddKyberwareWebhooks(builder.Configuration)
    .AddKyberwareIdentity(builder.Configuration)
    .AddKyberwareWorkers(builder.Configuration)
    .AddKyberwareBootstrap(builder.Configuration)
    .AddKyberwareControlRateLimiting(builder.Configuration);

WebApplication app = builder.Build();

RenamedSettings.Log(app.Logger, oldNames);

KyberwareControlOptions control = app.Services.GetRequiredService<IOptions<KyberwareControlOptions>>().Value;

// First, before anything reads an address. Behind Caddy or an ingress every request arrives from the
// proxy, and that address keys the abuse-report and failed-authentication limiters and feeds
// probabilistic matching; unresolved, one client spends everybody's budget. Installed only when the
// deployment names the proxy it sits behind (Kyberware:Control:Network).
if (app.Services.GetRequiredService<IOptions<ControlNetworkOptions>>().Value.UseForwardedHeaders)
{
    app.UseForwardedHeaders();
}

// An unhandled exception leaves as an RFC 9457 document like every other failure, so an integrator
// never has to parse two error formats. UseStatusCodePages turns a bare status — a 405, a 415 the
// framework produced before any handler ran — into the same shape.
app.UseExceptionHandler(static errors => errors.Run(static context =>
    KyberwareProblem.ForStatus(context.Response.StatusCode).ExecuteAsync(context)));
app.UseStatusCodePages(static context =>
    KyberwareProblem.ForStatus(context.HttpContext.Response.StatusCode).ExecuteAsync(context.HttpContext));

// The headers of all control-plane responses (API, health, docs). They are set when the response starts,
// because the exception handler clears what is set before.
app.Use(static (context, next) =>
{
    context.Response.OnStarting(
        static state =>
        {
            HttpContext http = (HttpContext)state;
            IHeaderDictionary headers = http.Response.Headers;
            headers.TryAdd("X-Content-Type-Options", "nosniff");
            headers.TryAdd("X-Frame-Options", "DENY");
            headers.TryAdd("Referrer-Policy", "no-referrer");

            if (ManagementApi.Owns(http.Request))
            {
                headers.TryAdd(ManagementApiVersion.Header, ManagementApiVersion.Value);
            }

            return Task.CompletedTask;
        },
        context);

    return next();
});

app.UseRouting();
app.UseMiddleware<DeprecatedRouteMiddleware>();
app.UseMiddleware<RouteRefusalMiddleware>();
app.UseCors();
app.UseMiddleware<BodyLimitMiddleware>();

// Buffering has to be switched on before minimal APIs bind the body, which happens before endpoint
// filters run. It applies only to writes that actually carry an Idempotency-Key.
app.UseMiddleware<IdempotencyBufferingMiddleware>();

// At most one credential per request: two credentials could otherwise authenticate as one
// tenant and authorise as another. Checked before any authentication scheme runs.
app.UseMiddleware<KyberwareSingleCredentialMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

// The whole of tenant isolation: the caller's tenant is pushed into the ambient tenant context and
// every query filter downstream reads it. No handler compares a tenant identifier, which is what
// makes a foreign identifier indistinguishable from an unknown one.
//
// It runs AFTER authorization on purpose. An endpoint policy re-authenticates with its own schemes
// and replaces HttpContext.User with the principal it accepted; the scope must come from that
// principal, never from the default scheme's, or the request is scoped to one tenant and authorised
// as another.
app.UseMiddleware<KyberwareTenantScopeMiddleware>();

app.UseRateLimiter();
app.UseMiddleware<QueryCheckMiddleware>();

app.MapLinks();
app.MapCampaigns();
app.MapDomains();
app.MapApps();
app.MapTenants();
app.MapApiKeys();
app.MapAnalytics();
app.MapAttribution();
app.MapAbuse();
app.MapWebhooks();
app.MapJwks();
app.MapHealth();
app.MapMetrics();
app.MapAuthConfig();

if (app.Environment.IsDevelopment() || control.ExposeApiDocs)
{
    // The document and its reader are enabled in Development, or when explicitly opted into via
    // Kyberware:Control:ExposeApiDocs (and always subject to read rate limiting).
    app.MapOpenApi()
        .AllowAnonymous()
        .RequireRateLimiting(KyberwareRateLimitPolicies.Read);

    app.MapScalarApiReference(options => options
            .WithTitle("Kyberware — control plane")
            .WithTheme(ScalarTheme.BluePlanet)
            .AddDocument(ControlCoreServiceCollectionExtensions.OpenApiDocumentName))
        .AllowAnonymous()
        .RequireRateLimiting(KyberwareRateLimitPolicies.Read);
}

await app.RunAsync();

/// <summary>
/// Entry point marker, so that the integration tests can reference this assembly's host with
/// <c>WebApplicationFactory&lt;Program&gt;</c>.
/// </summary>
/// <remarks>
/// A top-level program's generated entry point class is internal, and the test projects already have
/// <c>InternalsVisibleTo</c>, so declaring the partial class is all that is needed.
/// </remarks>
public partial class Program;
