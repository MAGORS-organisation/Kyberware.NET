using System.Diagnostics.Metrics;

using Kyberware.Persistence.Fast.Attribution;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Configuration;
using Kyberware.Persistence.Fast.Data;
using Kyberware.Persistence.Fast.Links;
using Kyberware.Persistence.Fast.Telemetry;
using Kyberware.Persistence.Fast.WellKnown;

using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registers the hot-path persistence module.
/// </summary>
/// <remarks>
/// This is the module's entire public composition surface: one call, everything declarative, nothing
/// for a host to wire by hand. The module has no endpoints of its own, so it has no matching
/// <c>Map…</c> extension.
/// </remarks>
public static class FastPersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Name of the <see cref="RedisCacheOptions"/> of the shared connection to Valkey. The options of the second
    /// cache level have no name.
    /// </summary>
    public const string SharedValkeyConnection = "shared";

    /// <summary>
    /// Adds the Dapper and Npgsql hot-path data access, the batched event writers and the two-level
    /// link cache.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">
    /// The application configuration. Read: <c>ConnectionStrings:Postgres</c> (required),
    /// <c>ConnectionStrings:PostgresRead</c> (optional read replica),
    /// <c>ConnectionStrings:Valkey</c> (optional L2 cache), <c>Kyberware:Edge:Cache</c> and
    /// <c>Kyberware:Persistence:Fast</c>.
    /// </param>
    /// <returns>The same collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The primary connection string is missing, or an option is malformed or out of range. Validation
    /// happens here rather than through <c>ValidateOnStart</c> because the data annotations validator is
    /// reflective and this assembly stays ahead-of-time friendly; the effect is the same, the
    /// process refuses to start.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Registrations use <c>TryAdd</c> throughout, so a host that wants to substitute a port — a fake
    /// <see cref="ILinkStore"/> in an integration test, for instance — registers it first and this call
    /// leaves it alone.
    /// </para>
    /// <para>
    /// The L2 cache is opt-in by configuration: with <c>ConnectionStrings:Valkey</c> present the shared
    /// level is a Valkey instance reached over the Redis protocol, and without it <c>HybridCache</c>
    /// runs L1-only. It is a configuration value rather than a code path so that a deployment with a
    /// shared cache and one without it run the same binary.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddKyberwareFastPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        FastPersistenceOptions options = FastPersistenceOptions.FromConfiguration(configuration);
        EdgeCacheOptions cacheOptions = EdgeCacheOptions.FromConfiguration(configuration);

        string primaryConnectionString = RequireConnectionString(configuration, FastPersistenceOptions.PrimaryConnectionStringName);
        string? readConnectionString = Trimmed(configuration.GetConnectionString(FastPersistenceOptions.ReadConnectionStringName));
        string? cacheConnectionString = Trimmed(configuration.GetConnectionString(FastPersistenceOptions.CacheConnectionStringName));

        services.TryAddSingleton(options);
        services.TryAddSingleton(cacheOptions);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(static sp => new FastPersistenceMetrics(sp.GetService<IMeterFactory>()));

        AddDataSources(services, options, primaryConnectionString, readConnectionString);
        AddStores(services);
        AddEventPipeline(services);
        AddCache(services, cacheOptions, cacheConnectionString);

        return services;
    }

    /// <summary>
    /// Registers the write pool and the read pool.
    /// </summary>
    /// <remarks>
    /// The primary pool carries the long command timeout because a binary <c>COPY</c> has no command
    /// object whose timeout could be raised per call; every read command sets its own short timeout
    /// explicitly, so the pool default never applies to a query on the resolve path.
    /// </remarks>
    private static void AddDataSources(
        IServiceCollection services,
        FastPersistenceOptions options,
        string primaryConnectionString,
        string? readConnectionString)
    {
        services.TryAddSingleton(sp => BuildDataSource(
            sp,
            primaryConnectionString,
            options,
            options.ApplicationName,
            options.WriteCommandTimeoutSeconds));

        services.TryAddSingleton(sp => readConnectionString is null
            ? new KyberwareReadDataSource(sp.GetRequiredService<NpgsqlDataSource>(), isReplica: false)
            : new KyberwareReadDataSource(
                BuildDataSource(
                    sp,
                    readConnectionString,
                    options,
                    string.Concat(options.ApplicationName, "-read"),
                    options.CommandTimeoutSeconds),
                isReplica: true));
    }

    private static void AddStores(IServiceCollection services)
    {
        services.TryAddSingleton<ILinkStore, DapperLinkStore>();
        services.TryAddSingleton<IDomainConfigStore, DapperDomainConfigStore>();
        services.TryAddSingleton<IClickLookup, DapperClickLookup>();
        services.TryAddSingleton<IClaimCodeWriter, DapperClaimCodeWriter>();
        services.TryAddSingleton<ILoginHintStore, DapperLoginHintStore>();
    }

    /// <summary>
    /// Registers the bounded sink, the writers of the click events and of the SDK events, and the background drain loop.
    /// </summary>
    /// <remarks>
    /// The sink is registered twice on purpose: once by its concrete type, which the drain loop needs
    /// for the channel's read side, and once as <see cref="IClickEventSink"/> resolving to the very same
    /// instance. Two instances would mean the edge writing into a channel nobody reads.
    /// </remarks>
    private static void AddEventPipeline(IServiceCollection services)
    {
        services.TryAddSingleton<ChannelClickEventSink>();
        services.TryAddSingleton<IClickEventSink>(static sp => sp.GetRequiredService<ChannelClickEventSink>());
        services.TryAddSingleton<IClickEventWriter, CopyClickEventWriter>();
        services.TryAddSingleton<ISdkEventWriter, SdkEventBatchWriter>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ClickEventBatchWriter>());
    }

    private static void AddCache(IServiceCollection services, EdgeCacheOptions cacheOptions, string? cacheConnectionString)
    {
        IHybridCacheBuilder cache = services.AddHybridCache(options =>
        {
            options.DefaultEntryOptions = cacheOptions.DefaultEntryOptions;

            // Tag metrics are what make an invalidation storm visible; without them a mass removal
            // looks identical to a cold cache.
            options.ReportTagMetrics = true;
        });

        _ = cache.AddSerializerFactory<SourceGeneratedHybridCacheSerializerFactory>();

        // The memory of the process holds the first cache level, and the visitors decide what it has. Each entry has a size.
        services.Configure<MemoryCacheOptions>(static memory => memory.SizeLimit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4);

        if (cacheConnectionString is not null)
        {
            services.AddKyberwareValkey(cacheConnectionString);

            // HybridCache hides a dead L2 from the request path on purpose, so the only thing that
            // can report the shared cache as down is a probe on a clock.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, DistributedCacheProbe>());

            services.AddKyberwareValkeyTokenReplayGuard();
        }

        services.TryAddSingleton<ILinkCacheInvalidator, LinkCacheInvalidator>();
        services.TryAddSingleton<ValkeyRateLimitStore>();
    }

    /// <summary>
    /// Registers the connections to Valkey: the shared one, and the one of the second cache level.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">The value of <c>ConnectionStrings:Valkey</c>.</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// Both take their options from the container, so that a host can decide how long it waits for Valkey: the
    /// control plane has the patience of the client, and the edge node does not.
    /// </remarks>
    public static IServiceCollection AddKyberwareValkey(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.Configure<RedisCacheOptions>(
            SharedValkeyConnection,
            redis => redis.ConfigurationOptions = ValkeyOptions(connectionString));
        services.TryAddSingleton<IConnectionMultiplexer>(static sp => ConnectionMultiplexer.Connect(
            sp.GetRequiredService<IOptionsMonitor<RedisCacheOptions>>().Get(SharedValkeyConnection).ConfigurationOptions!));

        // Valkey speaks the Redis protocol, so the StackExchange.Redis backed IDistributedCache is the L2
        // implementation; HybridCache picks it up simply by it being registered.
        services.AddStackExchangeRedisCache(redis =>
        {
            redis.ConfigurationOptions = ValkeyOptions(connectionString);
            redis.InstanceName = "kyberware:";
        });

        return services;
    }

    private static ConfigurationOptions ValkeyOptions(string connectionString)
    {
        ConfigurationOptions options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = false;

        // The largest reply is a cache entry, and HybridCache stores none above 1 MiB. The client itself would
        // accept 2 GiB, and an array of small elements takes about 30 times its size in memory, so a compromised
        // server could fill the memory of the process.
        options.MaxReplySize = 2 * 1024 * 1024;

        return options;
    }

    /// <summary>
    /// Registers <see cref="ValkeyTokenReplayGuard"/> as the shared <see cref="ITokenReplayGuard"/>
    /// when Valkey is configured, overriding the in-memory default registered by <c>AddKyberwareCrypto</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection, for chaining.</returns>
    public static IServiceCollection AddKyberwareValkeyTokenReplayGuard(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<ITokenReplayGuard, ValkeyTokenReplayGuard>());
        return services;
    }

    private static NpgsqlDataSource BuildDataSource(
        IServiceProvider serviceProvider,
        string connectionString,
        FastPersistenceOptions options,
        string applicationName,
        int commandTimeoutSeconds)
    {
        // These settings are owned by Kyberware:Persistence:Fast rather than by the connection string,
        // so that there is exactly one place that decides them. Anything else in the connection string
        // is left untouched.
        var connection = new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = applicationName,
            MaxPoolSize = options.MaxPoolSize,
            MinPoolSize = options.MinPoolSize,
            CommandTimeout = commandTimeoutSeconds,
            Timeout = options.CommandTimeoutSeconds,
            Pooling = true,
        };

        var builder = new NpgsqlDataSourceBuilder(connection.ConnectionString);

        ILoggerFactory? loggerFactory = serviceProvider.GetService<ILoggerFactory>();

        if (loggerFactory is not null)
        {
            // Parameter logging stays off. A resolve parameter is a host and a slug, and a click lookup
            // parameter is a click identifier; logging them would put user-identifying values into logs
            // at information level, which is forbidden.
            _ = builder.UseLoggerFactory(loggerFactory);
        }

        return builder.Build();
    }

    private static string RequireConnectionString(IConfiguration configuration, string name)
    {
        string? value = Trimmed(configuration.GetConnectionString(name));

        return value ?? throw new InvalidOperationException(
            $"Connection string '{name}' is required by Kyberware.Persistence.Fast and was not configured.");
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
