using Kyberware.Persistence.Roles;

using Microsoft.EntityFrameworkCore.Design;

namespace Kyberware.Persistence;

/// <summary>
/// Builds a <see cref="KyberwareDbContext"/> for the EF Core command line tools.
/// </summary>
/// <remarks>
/// <para>
/// This project is a class library with no host, so <c>dotnet ef</c> has nothing to bootstrap from.
/// Without this factory the tools would have to start an application, which would mean a migration
/// could only be generated where a working configuration — and in practice a running database —
/// already exists. Generating a migration is a design-time activity and must not need either.
/// </para>
/// <para>
/// The connection string is read from <c>KYBERWARE_DESIGN_TIME_CONNECTION</c>, then from
/// <c>ConnectionStrings__Postgres</c>, and finally falls back to a local development default. None
/// of the three is contacted while scaffolding: EF Core only needs the provider to know how to
/// render SQL. The default is deliberately a localhost one with throwaway credentials, so that a
/// mistyped command cannot reach anything real.
/// </para>
/// </remarks>
public sealed class KyberwareDesignTimeDbContextFactory : IDesignTimeDbContextFactory<KyberwareDbContext>
{
    /// <summary>Environment variable naming the database to scaffold against.</summary>
    public const string ConnectionEnvironmentVariable = "KYBERWARE_DESIGN_TIME_CONNECTION";

    /// <summary>Standard .NET configuration override for the same connection string.</summary>
    public const string ConfigurationEnvironmentVariable = "ConnectionStrings__Postgres";

    /// <summary>Local development fallback, used when neither variable is set.</summary>
    public const string LocalDevelopmentConnection =
        "Host=localhost;Port=5432;Database=kyberware;Username=kyberware;Password=kyberware;Include Error Detail=true";

    /// <summary>
    /// The longest time that one command of the migration bundle can take, in seconds. Its first command locks the
    /// history table, which a running <c>pg_dump</c> holds until it ends, and the 30 seconds of Npgsql are too short for
    /// that. The migration job of the Helm chart ends after 900 seconds.
    /// </summary>
    private const int CommandTimeoutSeconds = 600;

    /// <inheritdoc />
    public KyberwareDbContext CreateDbContext(string[] args)
    {
        string connectionString =
            FirstNonEmpty(
                Environment.GetEnvironmentVariable(ConnectionEnvironmentVariable),
                Environment.GetEnvironmentVariable(ConfigurationEnvironmentVariable))
            ?? LocalDevelopmentConnection;

        return CreateDbContext(
            connectionString,
            Environment.GetEnvironmentVariable(ServiceRoles.ControlVariable),
            Environment.GetEnvironmentVariable(ServiceRoles.EdgeVariable),
            Console.Out);
    }

    /// <summary>Opens the context that the migration bundle uses, with its settings.</summary>
    /// <param name="connectionString">The connection of the role that owns the tables.</param>
    /// <param name="controlLogin">The login of the control plane, or <see langword="null"/> when it uses the same role.</param>
    /// <param name="edgeLogin">The login of the edge node, or <see langword="null"/> when it uses the same role.</param>
    /// <param name="output">Receives what the bundle did with the roles.</param>
    /// <returns>The context.</returns>
    public static KyberwareDbContext CreateDbContext(string connectionString, string? controlLogin, string? edgeLogin, TextWriter output)
    {
        ServiceRoles roles = new(connectionString, controlLogin, edgeLogin, output);

        DbContextOptionsBuilder<KyberwareDbContext> builder = new();
        builder.UseNpgsql(
            connectionString,
            npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(KyberwareDbContext).Assembly.FullName);
                npgsql.MigrationsHistoryTable(KyberwarePersistenceOptions.MigrationsHistoryTable);
                npgsql.CommandTimeout(CommandTimeoutSeconds);

                // When a connection opens, Npgsql reads the types of the database. This statement compares columns of different types,
                // so an operator in the schema public could have priority over the one of PostgreSQL, and its code would run with the
                // rights of the owner. A migration needs only the types that Npgsql knows without this statement.
                npgsql.ConfigureDataSource(static source => source.ConfigureTypeLoading(static types => types.EnableTypeLoading(false)));
            });

        // The hook of EF Core that runs after each migration run, also when no migration was pending. It has nothing to
        // do with data here. The bundle calls the first one.
        builder.UseSeeding((context, _) => roles.ApplyAsync(context, CancellationToken.None).GetAwaiter().GetResult());
        builder.UseAsyncSeeding((context, _, token) => roles.ApplyAsync(context, token));

        // The model is built here, and building it evaluates nothing that needs a tenant: the query
        // filters only read ITenantContext when a query executes. A context that throws on the
        // first tenant scoped query is exactly right for a tool that must never run one.
        return new KyberwareDbContext(builder.Options, new AmbientTenantContext(), TimeProvider.System);
    }

    /// <summary>Returns the first value that is neither null nor blank.</summary>
    /// <param name="candidates">The values to consider, in order of precedence.</param>
    /// <returns>The first usable value, or <see langword="null"/>.</returns>
    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
