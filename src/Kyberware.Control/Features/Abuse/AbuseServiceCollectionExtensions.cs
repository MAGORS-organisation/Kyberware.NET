using System.Net;
using System.Threading.RateLimiting;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Primitives;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registration of the abuse module.
/// </summary>
/// <remarks>
/// One call from <c>Kyberware.Control/Program.cs</c> brings up the target URL safety pipeline, the public
/// notice and action form's rate limit, and the enforcement service behind quarantine. The nightly
/// re-check that uses all three is a worker and is registered by <c>AddKyberwareWorkers</c>.
/// </remarks>
public static class AbuseServiceCollectionExtensions
{
    /// <summary>
    /// Name of the rate limiter policy applied to the public abuse form (five per hour per
    /// IP address).
    /// </summary>
    public const string ReportRateLimitPolicy = "kyberware-abuse-report";

    /// <summary>
    /// Registers the abuse module: options, the URL safety checker and its reputation providers,
    /// the quarantine service and the rate limit of the public form.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Application configuration, read for <c>Kyberware:Abuse</c>.</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// The reputation providers are registered additively and consulted in order, local blocklist
    /// first. That order is a policy statement: the operator's own list beats any feed, because it
    /// is how a deployment answers a complaint in the minute it arrives.
    /// </para>
    /// <para>
    /// No resilience handler is attached to the reputation client. A retrying handler would turn a
    /// slow feed into a slow link creation, and the pipeline already treats an unreachable source
    /// as "no opinion" rather than as approval — the safe answer, reached faster.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddKyberwareAbuse(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AbuseOptions>()
            .Bind(configuration.GetSection(AbuseOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                static options => !options.UrlHausEnabled || !string.IsNullOrWhiteSpace(options.UrlHausAuthKey),
                AbuseOptions.MissingUrlHausAuthKeyMessage)
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AbuseMetrics>();
        services.TryAddSingleton<ReporterEmailHasher>();

        services.AddHttpClient(UrlHausReputationProvider.HttpClientName, static client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("kyberware-control/1.0 (+https://kyberware.net)");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });

        // Order matters and is expressed by registration order: the operator's list, then the feed.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IUrlReputationProvider, BlocklistReputationProvider>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IUrlReputationProvider, UrlHausReputationProvider>());

        services.AddPublicHostResolver();
        services.TryAddSingleton<IUrlSafetyChecker, DefaultUrlSafetyChecker>();

        services.TryAddScoped<AbuseLinkLocator>();
        services.TryAddScoped<LinkQuarantineService>();

        AddReportRateLimit(services);

        return services;
    }

    /// <summary>Adds the fixed window limiter the public form runs behind.</summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// <para>
    /// A fixed window of one hour keyed by the caller's address, allowing
    /// <see cref="AbuseOptions.ReportsPerHourPerIp"/> reports (five by default). Fixed rather than
    /// sliding because the limit exists to stop a flood, not to smooth a legitimate burst: nobody
    /// files five genuine abuse reports a minute apart. All replicas count together in Valkey.
    /// </para>
    /// <para>
    /// <c>AddRateLimiter</c> configures options additively, so calling it here composes with the
    /// control plane's own limits rather than replacing them. Whether the limit is enforced still
    /// depends on the host running the rate limiting middleware, which is the composition root's
    /// job.
    /// </para>
    /// </remarks>
    private static void AddReportRateLimit(IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            // A rejected request is answered with 429 and a Retry-After, never with 503, which is
            // the framework default and would tell a caller to try again immediately.
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(ReportRateLimitPolicy, static httpContext =>
            {
                AbuseOptions abuse = httpContext.RequestServices
                    .GetRequiredService<IOptionsMonitor<AbuseOptions>>()
                    .CurrentValue;

                string key = PartitionKey(httpContext.Connection.RemoteIpAddress);

                ValkeyRateLimitStore? store = httpContext.RequestServices.GetService<ValkeyRateLimitStore>();

                return RateLimitPartition.Get(
                    key,
                    address => ValkeyBackedRateLimiter.FixedWindow(
                        "ctrl:abuse|" + address,
                        abuse.ReportsPerHourPerIp,
                        TimeSpan.FromHours(1),
                        store));
            });
        });
    }

    /// <summary>
    /// Builds the partition key for one caller.
    /// </summary>
    /// <param name="address">The remote address, or <see langword="null"/>.</param>
    /// <returns>The key.</returns>
    /// <remarks>
    /// IPv6 callers are partitioned by their /64 prefix rather than by the exact address: a single
    /// residential connection is routinely handed a whole /64, so keying on the full address would
    /// hand one household an unlimited quota. A request with no address at all — a unix socket, a
    /// misconfigured proxy — shares one bucket, which fails towards the limit rather than around
    /// it. The key never reaches a log.
    /// </remarks>
    private static string PartitionKey(IPAddress? address) =>
        IpAddressNormalization.PartitionKey64(address, "unknown");
}
