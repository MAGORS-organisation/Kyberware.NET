using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Apps;
using Kyberware.Control.Features.Campaigns;
using Kyberware.Control.Features.Domains;
using Kyberware.Control.Features.Health;
using Kyberware.Control.Features.Links;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Features.Tenants;
using Kyberware.Control.Infrastructure;
using Kyberware.Control.Infrastructure.OpenApi;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Primitives;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The single composition entry point of the control-plane core.
/// </summary>
/// <remarks>
/// Everything here is either policy the endpoints share — the wire format, the problem document
/// writer, the identifier generator — or a service more than one feature slice needs. A registration
/// used by exactly one slice belongs in that slice, not here.
/// </remarks>
public static class ControlCoreServiceCollectionExtensions
{
    /// <summary>Name of the OpenAPI document the control plane publishes.</summary>
    public const string OpenApiDocumentName = "v1";

    /// <summary>
    /// Name of the CORS policy of the SDK routes under <c>/v1</c>: any origin, header credentials only.
    /// </summary>
    public const string SdkCorsPolicy = "kyberware-sdk";

    /// <summary>
    /// Registers the control-plane options, the shared services and the OpenAPI document.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">
    /// Application configuration; reads <c>Kyberware:Control</c> and <c>ConnectionStrings:Valkey</c>.
    /// </param>
    /// <returns>The same collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static IServiceCollection AddKyberwareControlCore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<KyberwareControlOptions>()
            .Bind(configuration.GetSection(KyberwareControlOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Refused at start-up: with forwarded headers on and no proxy that parses, the framework
        // would trust X-Forwarded-For from every peer.
        services.AddOptions<ControlNetworkOptions>()
            .Bind(configuration.GetSection(ControlNetworkOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                static network => !network.UseForwardedHeaders
                    || TrustedProxies.TryParse(network.KnownProxies, network.KnownNetworks, out _),
                ControlNetworkOptions.SectionName + ": UseForwardedHeaders is on, so KnownProxies or "
                    + "KnownNetworks must name at least one proxy and every entry must parse. With none, "
                    + "X-Forwarded-For would be trusted from any client.")
            .ValidateOnStart();

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ControlNetworkOptions>>(static (options, configured) =>
            {
                ControlNetworkOptions network = configured.Value;

                if (!network.UseForwardedHeaders
                    || !TrustedProxies.TryParse(network.KnownProxies, network.KnownNetworks, out TrustedProxies? trusted))
                {
                    return;
                }

                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = network.ForwardLimit;

                // Replaced, never merely cleared: two empty lists mean "trust every peer".
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();

                foreach (System.Net.IPAddress address in trusted.Addresses)
                {
                    options.KnownProxies.Add(address);
                }

                foreach (System.Net.IPNetwork trustedNetwork in trusted.Networks)
                {
                    options.KnownIPNetworks.Add(trustedNetwork);
                }
            });

        services.AddOptions<ControlPrivacyOptions>()
            .Bind(configuration.GetSection(ControlPrivacyOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);

        // The SDK routes (/v1) are called from customers' web pages with a publishable key in a header
        // and no cookie, so any origin may call them. Nothing else answers cross-origin: there is no
        // default policy, so the browser's same-origin rule stays in force for the administration API.
        services.AddCors(options =>
        {
            options.AddPolicy(SdkCorsPolicy, policy => policy
                .AllowAnyOrigin()
                .WithHeaders("Authorization", "Content-Type", "X-Kyberware-Sdk-Key", "traceparent", "tracestate")
                .WithMethods("GET", "POST")

                // Without this, a browser hides the header from the page, and the Web SDK does not know how long it waits.
                .WithExposedHeaders("Retry-After")
                .SetPreflightMaxAge(TimeSpan.FromHours(1)));
        });

        AddWireFormat(services);
        AddSharedServices(services, configuration);
        AddOutboundHttp(services);
        AddHealthChecks(services);
        AddOpenApi(services);

        return services;
    }

    /// <summary>
    /// Configures the wire format and the problem documents.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// <para>
    /// The serializer options are the ones of <see cref="KyberwareJson.Default"/>: snake_case property names,
    /// snake_case string enumerations, nulls omitted when writing, dictionary keys left alone. The
    /// last of those matters more than it looks — UTM parameters and attribution evidence are data,
    /// and renaming their keys would corrupt them.
    /// </para>
    /// <para>
    /// Reading is strict. Property matching is case sensitive, trailing commas and comments are refused
    /// and the depth is capped, so a hostile payload cannot exhaust the stack.
    /// <see cref="KyberwareJson.AddRequestRules"/> refuses, for example, an unknown member. The SDK routes
    /// have a reader of their own: it ignores an unknown member, because an app can be newer than the server.
    /// </para>
    /// </remarks>
    private static void AddWireFormat(IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(static options =>
        {
            KyberwareJson.Configure(options.SerializerOptions);
            KyberwareJson.AddRequestRules(options.SerializerOptions);
        });

        // A body that cannot be read is an answer and not an exception, in Development too.
        services.Configure<RouteHandlerOptions>(static options => options.ThrowOnBadRequest = false);

        // A lost PostgreSQL is a 503 with Retry-After, never a 500. Registered ahead of the
        // problem-details fallback, which handles everything this one declines.
        services.AddExceptionHandler<DependencyUnavailableExceptionHandler>();
        services.AddExceptionHandler<UnstorableTextExceptionHandler>();

        // The first writer that accepts a request writes its document, so this one comes before the one of the framework.
        services.AddSingleton<IProblemDetailsWriter, KyberwareProblemWriter>();
        services.AddProblemDetails();
    }

    /// <summary>Registers the services the feature slices share.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <remarks>
    /// The cache invalidator is registered here rather than left to the edge's module. The control
    /// plane is what changes a link, and a change the edge cannot be told about is a change that
    /// takes effect whenever the cached entry happens to expire — which is exactly what has to be ruled
    /// out. It is the same implementation the edge registers, over the same two-level cache, so a
    /// removal reaches both levels on every replica.
    /// </remarks>
    private static void AddSharedServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(static provider => new SnowflakeIdGenerator(
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IOptions<KyberwareControlOptions>>().Value.NodeId
                ?? KyberwareControlOptions.DeriveNodeId(Environment.MachineName)));

        services.TryAddSingleton<IRoutingEngine, RoutingEngine>();
        services.TryAddSingleton<LinkPresentation>();

        services.TryAddScoped<CampaignStore>();
        services.TryAddScoped<LinkWriteService>();
        services.TryAddScoped<AppDomainPairings>();
        services.TryAddScoped<TenantAdministration>();
        services.TryAddScoped<DomainVerificationService>();
        services.TryAddSingleton<IDnsTxtResolver, UdpDnsTxtResolver>();
        services.TryAddSingleton<DomainOwnershipVerifier>();
        services.TryAddScoped<DomainOwnershipRule>();

        services.AddHybridCache(options => options.ReportTagMetrics = true);

        string? valkey = configuration.GetConnectionString("Valkey");

        if (!string.IsNullOrWhiteSpace(valkey))
        {
            // Without a connection string the cache is in-process only.
            services.AddKyberwareValkey(valkey);
            services.AddKyberwareValkeyTokenReplayGuard();
        }

        services.TryAddSingleton<ILinkCacheInvalidator, LinkCacheInvalidator>();
        services.TryAddScoped<EdgeCaches>();
        services.TryAddSingleton<ValkeyRateLimitStore>();
    }

    /// <summary>
    /// Registers the outbound client used to fetch association files.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// A verification target is a customer-supplied host name, which makes this an outbound request
    /// to an address the customer chooses — the shape of an SSRF attack. The handler validates the address at
    /// the socket rather than the name before it, so nothing can move between the check and the
    /// connection, and it never follows a redirect on its own.
    /// </remarks>
    private static void AddOutboundHttp(IServiceCollection services)
    {
        services.AddPublicHostResolver();
        services.AddHttpClient(DomainVerificationService.HttpClientName, static (provider, client) =>
        {
            Kyberware.Control.Workers.WorkerOptions? workers =
                provider.GetService<Microsoft.Extensions.Options.IOptions<Kyberware.Control.Workers.WorkerOptions>>()?.Value;
            int timeoutSeconds = Math.Clamp(workers?.DomainVerification.FetchTimeoutSeconds ?? 10, 1, 120);
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("kyberware-control/1.0 (+https://kyberware.net)");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        })
            .ConfigurePrimaryHttpMessageHandler(
                static provider => PublicEndpointGuard.CreateHandler(
                    TimeSpan.FromSeconds(5), provider.GetRequiredService<PublicHostResolver>()));
    }

    /// <summary>Registers the readiness check.</summary>
    /// <param name="services">The service collection.</param>
    private static void AddHealthChecks(IServiceCollection services) =>
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>(
                "postgres",
                tags: [HealthEndpointExtensions.ReadyTag]);

    /// <summary>
    /// Registers the OpenAPI 3.1 document.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// The document has three sources. The texts of a route are its <c>WithSummary</c> and <c>WithDescription</c>, and the
    /// texts of a member are its XML comment in <c>Kyberware.Domain</c>. <see cref="OperationContractTransformer"/> takes the
    /// credential and the answers from the metadata that the pipeline reads. <see cref="DocumentContractTransformer"/> adds
    /// what the operations share. The contract tests compare the document with <c>openapi/kyberware-control.json</c>.
    /// </remarks>
    private static void AddOpenApi(IServiceCollection services) =>
        services.AddOpenApi(OpenApiDocumentName, options =>
        {
            options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
            options.AddDocumentTransformer(static (document, context, cancellationToken) =>
            {
                document.Info = new()
                {
                    Title = "Kyberware — control plane",
                    Version = "v1",
                    Description =
                        "Management of short links, campaigns, domains, applications, webhooks, tenants, and keys, with "
                        + "attribution and analytics. Each error is a problem document (RFC 9457) with a stable `type`. A client "
                        + "must accept a new member and a new value of an answer: `examples` has the known values. "
                        + "A time without `Z` and without an offset is UTC. "
                        + "`x-minimum-role` is the weakest role that can use a route, and `x-instance-operator` marks the routes "
                        + "of the instance operator. Each route can also answer `500`, and `408` when a body does not arrive in time. "
                        + "An answer can have more headers than this "
                        + "document says. A route with `deprecated` works until the next major version, and each of its answers has "
                        + "the header `Deprecation` (RFC 9745). Most writes accept an `Idempotency-Key`: the same key with the same body gives the "
                        + "stored answer again, and the same key with a different body is a conflict. A request that creates an "
                        + "API key or an SDK key never gets the stored answer, because the secret is shown only once: the answer "
                        + "is `409` with the reason `one_time_secret` and the `issued_id` of the key.",
                };

                return Task.CompletedTask;
            });

            options.AddSchemaTransformer<ConverterSchemaTransformer>();
            options.AddOperationTransformer<OperationContractTransformer>();
            options.AddDocumentTransformer<DocumentContractTransformer>();
        });
}
