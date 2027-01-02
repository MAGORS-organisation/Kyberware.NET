using Kyberware.Domain.Ports;
using Kyberware.Persistence;
using Kyberware.Persistence.Repositories;

using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registers the control-plane persistence module.
/// </summary>
public static class KyberwarePersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Adds the control-plane <see cref="KyberwareDbContext"/>, the tenant context and every repository
    /// the control plane needs.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Configuration carrying <c>ConnectionStrings:Postgres</c> and the
    /// optional <c>Kyberware:Persistence</c> section.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <c>ConnectionStrings:Postgres</c> is missing or blank.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The connection string is validated here rather than on first use. A control plane that
    /// starts and then fails every request is worse than one that refuses to start, and the failure
    /// is a configuration mistake that a deployment wants to see immediately.
    /// </para>
    /// <para>
    /// The context is registered with <c>AddDbContext</c> and not with the pooling variant on
    /// purpose: a pooled context may only take <c>DbContextOptions</c> in its constructor, and this
    /// one also takes the tenant context and the clock. Pooling buys throughput on the resolve
    /// path, which does not use EF Core at all, so there is nothing to trade away here.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddKyberwarePersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        string? connectionString =
            configuration.GetConnectionString(KyberwarePersistenceOptions.ConnectionStringName);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "The control plane needs a PostgreSQL connection string in " +
                "ConnectionStrings:Postgres. Set it before calling AddKyberwarePersistence.");
        }

        services.AddOptions<KyberwarePersistenceOptions>()
            .Bind(configuration.GetSection(KyberwarePersistenceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITenantContext, AmbientTenantContext>();

        services.AddDbContext<KyberwareDbContext>((provider, builder) =>
        {
            KyberwarePersistenceOptions options =
                provider.GetRequiredService<IOptions<KyberwarePersistenceOptions>>().Value;

            var connectionBuilder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString)
            {
                MaxPoolSize = options.MaxPoolSize,
            };

            if (string.IsNullOrWhiteSpace(connectionBuilder.ApplicationName))
            {
                connectionBuilder.ApplicationName = options.ApplicationName;
            }

            builder.UseNpgsql(connectionBuilder.ConnectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(KyberwareDbContext).Assembly.FullName);
                npgsql.MigrationsHistoryTable(KyberwarePersistenceOptions.MigrationsHistoryTable);
                npgsql.CommandTimeout(options.CommandTimeoutSeconds);

                if (options.MaxRetryCount > 0)
                {
                    npgsql.EnableRetryOnFailure(
                        options.MaxRetryCount,
                        TimeSpan.FromSeconds(options.MaxRetryDelaySeconds),
                        errorCodesToAdd: null);
                }
            });

            // Every relationship in this model is configured without navigation properties and
            // between entity types that carry the tenant filter. EF Core cannot tell that the
            // filters agree by construction and warns that a required principal might be filtered
            // out; here it never is, because both ends are scoped to the same tenant.
            builder.ConfigureWarnings(warnings => warnings.Ignore(
                CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
        });

        services.TryAddScoped<RowByRowDbContextFactory>();
        services.TryAddScoped<TenantRepository>();
        services.TryAddScoped<ITenantLookup>(
            provider => provider.GetRequiredService<TenantRepository>());
        services.TryAddScoped<DomainRepository>();
        services.TryAddScoped<AppRepository>();
        services.TryAddScoped<LinkRepository>();
        services.TryAddScoped<ApiKeyRepository>();
        services.TryAddScoped<AttributionRepository>();
        services.TryAddScoped<AbuseRepository>();
        services.TryAddScoped<WebhookRepository>();
        services.TryAddScoped<IWebhookReplayStore>(
            provider => provider.GetRequiredService<WebhookRepository>());
        services.TryAddScoped<AuditLogWriter>();
        services.TryAddScoped<IAuditLogWriter>(
            provider => provider.GetRequiredService<AuditLogWriter>());
        services.TryAddScoped<IPrivacyErasureStore, PrivacyErasureStore>();
        services.TryAddScoped<IdempotencyStore>();

        // Singleton: it holds a claimed block of counter values in memory and hands them out
        // without a round trip. It opens its own scopes for the rare refill.
        services.TryAddSingleton<SlugSequenceAllocator>();

        return services;
    }
}
